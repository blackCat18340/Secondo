using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// The keys the brands that need one, and nothing else.
/// </summary>
internal sealed class SmartHomeSettings
{
    public XiaomiAccount? XiaomiAccount { get; set; }
    public List<XiaomiCloud.CloudDevice> XiaomiDevices { get; set; } = [];
    [JsonPropertyName("switchBotToken")]
    public string SwitchBotToken { get; set; } = string.Empty;

    [JsonPropertyName("switchBotSecret")]
    public string SwitchBotSecret { get; set; } = string.Empty;

    /// <summary>miIO device id to its 32-character token.</summary>
    /// <remarks>
    /// Keyed by both forms of the id: the decimal the cloud returns and the
    /// eight hex digits the handshake on the network reports.
    /// </remarks>
    [JsonPropertyName("miioTokens")]
    public Dictionary<string, string> MiioTokens { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>miIO device id to the name its owner gave it.</summary>
    [JsonPropertyName("miioNames")]
    public Dictionary<string, string> MiioNames { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>miIO device id to its model, which picks the command dialect.</summary>
    [JsonPropertyName("miioModels")]
    public Dictionary<string, string> MiioModels { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tuya gwId to its localKey.</summary>
    [JsonPropertyName("tuyaKeys")]
    public Dictionary<string, string> TuyaKeys { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// An infrared air conditioner's last "temperature,mode,fan", since the
    /// remote cannot be asked and its one command carries all three.
    /// </summary>
    [JsonPropertyName("infraredAirConditioners")]
    public Dictionary<string, string> InfraredAirConditioners { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Where the keys and the last scan live.
/// </summary>
/// <remarks>
/// The keys are secrets and go to Windows Credential Manager, the same place the
/// Spotify tokens go. The device list is not a secret and goes to a plain file,
/// because a deck key stores only a device id and needs the address it was last
/// seen at to act without waiting for a fresh scan.
/// </remarks>
internal static class SmartHomeStore
{
    private const string TargetName = "ScreenBridge.SmartHome";
    private const uint GenericCredential = 1;
    private const uint PersistLocalMachine = 2;

    private static SmartHomeSettings? _cached;

    internal static SmartHomeSettings Settings => _cached ??= Load();

    internal static SmartHomeSettings Load()
    {
        byte[]? data = ReadCredential(TargetName);
        if (data == null)
        {
            return new SmartHomeSettings();
        }
        try
        {
            if (Manifest(data) is { } manifest)
            {
                using var assembled = new MemoryStream();
                for (int index = 0; index < manifest.Chunks; index++)
                {
                    byte[]? part = ReadCredential(PartName(manifest, index));
                    if (part == null) return new SmartHomeSettings();
                    assembled.Write(part);
                }
                data = assembled.ToArray();
            }
            return JsonSerializer.Deserialize<SmartHomeSettings>(data)
                ?? new SmartHomeSettings();
        }
        catch (JsonException)
        {
            return new SmartHomeSettings();
        }
    }

    internal static void Save(SmartHomeSettings settings)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(settings);
        CredentialManifest? previous = Manifest(ReadCredential(TargetName));
        const int chunkSize = 2400;
        var next = new CredentialManifest(Guid.NewGuid().ToString("N"),
            (data.Length + chunkSize - 1) / chunkSize);
        int written = 0;
        try
        {
            for (; written < next.Chunks; written++)
            {
                int offset = written * chunkSize;
                WriteCredential(PartName(next, written), data.AsSpan(offset,
                    Math.Min(chunkSize, data.Length - offset)).ToArray());
            }
            WriteCredential(TargetName, JsonSerializer.SerializeToUtf8Bytes(next));
        }
        catch
        {
            for (int index = 0; index < written; index++)
                _ = CredDelete(PartName(next, index), GenericCredential, 0);
            throw;
        }
        _cached = settings;
        DeleteParts(previous);
    }

    private sealed record CredentialManifest(string Generation, int Chunks);

    private static CredentialManifest? Manifest(byte[]? data)
    {
        if (data == null) return null;
        try
        {
            var manifest = JsonSerializer.Deserialize<CredentialManifest>(data);
            return manifest is { Generation.Length: 32, Chunks: > 0 and <= 4096 }
                && Guid.TryParseExact(manifest.Generation, "N", out _) ? manifest : null;
        }
        catch (JsonException) { return null; }
    }

    private static string PartName(CredentialManifest manifest, int index) =>
        TargetName + "." + manifest.Generation + "." + index;

    private static void DeleteParts(CredentialManifest? manifest)
    {
        if (manifest == null) return;
        for (int index = 0; index < manifest.Chunks; index++)
            _ = CredDelete(PartName(manifest, index), GenericCredential, 0);
    }

    private static byte[]? ReadCredential(string target)
    {
        if (!CredRead(target, GenericCredential, 0, out nint pointer)) return null;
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

    private static void WriteCredential(string target, byte[] data)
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
                throw new IOException("The smart home keys could not be stored.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    internal static void Clear()
    {
        _cached = null;
        DeleteParts(Manifest(ReadCredential(TargetName)));
        _ = CredDelete(TargetName, GenericCredential, 0);
    }

    // ------------------------------------------------------------ device cache

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "smarthome-devices.json");

    internal static void SaveDevices(IReadOnlyList<SmartHomeDevice> devices)
    {
        try
        {
            string path = CachePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(devices));
        }
        catch (Exception error) when (error is IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            // A cache that cannot be written only costs a scan later.
        }
    }

    internal static List<SmartHomeDevice> LoadDevices()
    {
        try
        {
            string path = CachePath;
            if (!File.Exists(path))
            {
                return [];
            }
            return (JsonSerializer.Deserialize<List<SmartHomeDevice>>(
                File.ReadAllBytes(path)) ?? [])
                .Select(MiotSpec.RestoreCachedColorMetadata).ToList();
        }
        catch (Exception error) when (error is IOException or JsonException
            or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(
        string target,
        uint type,
        uint reservedFlag,
        out nint credential);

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
