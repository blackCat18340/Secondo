using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ScreenBridge.Windows;

/// <summary>
/// Windows Credential Manager, for the tokens and keys ScreenBridge keeps.
/// </summary>
/// <remarks>
/// A generic credential holds at most 2,560 bytes. A larger value is split
/// into parts, and the named credential then holds only the list of them, so
/// a reader never sees half of a new value next to half of the old one.
/// </remarks>
public static class CredentialVault
{
    private const uint GenericCredential = 1;
    private const uint PersistLocalMachine = 2;
    private const int MaximumBlob = 2560;
    private const int PartSize = 2400;

    public static byte[]? Read(string target)
    {
        byte[]? data = ReadOne(target);
        if (Manifest(data) is not { } manifest)
        {
            return data;
        }
        using var assembled = new MemoryStream();
        for (int index = 0; index < manifest.Chunks; index++)
        {
            byte[]? part = ReadOne(PartName(target, manifest, index));
            if (part == null) return null;
            assembled.Write(part);
        }
        return assembled.ToArray();
    }

    public static void Write(string target, byte[] data)
    {
        PartManifest? previous = Manifest(ReadOne(target));
        if (data.Length <= MaximumBlob)
        {
            WriteOne(target, data);
        }
        else
        {
            var next = new PartManifest(Guid.NewGuid().ToString("N"),
                (data.Length + PartSize - 1) / PartSize);
            int written = 0;
            try
            {
                for (; written < next.Chunks; written++)
                {
                    int offset = written * PartSize;
                    WriteOne(PartName(target, next, written),
                        data.AsSpan(offset, Math.Min(PartSize, data.Length - offset)).ToArray());
                }
                WriteOne(target, JsonSerializer.SerializeToUtf8Bytes(next));
            }
            catch
            {
                for (int index = 0; index < written; index++)
                    _ = CredDelete(PartName(target, next, index), GenericCredential, 0);
                throw;
            }
        }
        DeleteParts(target, previous);
    }

    public static void Delete(string target)
    {
        DeleteParts(target, Manifest(ReadOne(target)));
        _ = CredDelete(target, GenericCredential, 0);
    }

    private sealed record PartManifest(string Generation, int Chunks);

    private static PartManifest? Manifest(byte[]? data)
    {
        if (data == null) return null;
        try
        {
            var manifest = JsonSerializer.Deserialize<PartManifest>(data);
            return manifest is { Generation.Length: 32, Chunks: > 0 and <= 4096 }
                && Guid.TryParseExact(manifest.Generation, "N", out _) ? manifest : null;
        }
        catch (JsonException) { return null; }
    }

    private static string PartName(string target, PartManifest manifest, int index) =>
        target + "." + manifest.Generation + "." + index;

    private static void DeleteParts(string target, PartManifest? manifest)
    {
        if (manifest == null) return;
        for (int index = 0; index < manifest.Chunks; index++)
            _ = CredDelete(PartName(target, manifest, index), GenericCredential, 0);
    }

    private static byte[]? ReadOne(string target)
    {
        if (!CredRead(target, GenericCredential, 0, out nint pointer) || pointer == 0) return null;
        try
        {
            Credential credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.CredentialBlob == 0 || credential.CredentialBlobSize == 0) return null;
            byte[] data = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, data, 0, data.Length);
            return data;
        }
        finally { CredFree(pointer); }
    }

    private static void WriteOne(string target, byte[] data)
    {
        nint blob = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, blob, data.Length);
            var credential = new Credential
            {
                Type = GenericCredential,
                TargetName = target,
                CredentialBlobSize = checked((uint)data.Length),
                CredentialBlob = blob,
                Persist = PersistLocalMachine,
                UserName = Environment.UserName,
            };
            if (!CredWrite(ref credential, 0))
            {
                throw new IOException(
                    $"Windows Credential Manager could not store {target}.",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint reservedFlag, out nint credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint buffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string TargetName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        [MarshalAs(UnmanagedType.LPWStr)] public string? TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)] public string UserName;
    }
}
