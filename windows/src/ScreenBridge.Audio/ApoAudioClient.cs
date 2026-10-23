using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ScreenBridge.Audio;

public sealed record ApoAudioStatus(bool Available, bool Attached, string EndpointId,
    string EndpointName, string? Error, int Repairs, long ProducedFrames, long ConsumedFrames);

/// <summary>Only sound-effect PCM crosses this pipe. No microphone samples do.</summary>
internal sealed class ApoAudioClient(int? trustedTrialProcessId = null)
{
    internal const string PipeName = "ScreenBridge.Audio.v2";
    internal const int Magic = 0x53424132;
    internal const int MaximumSamples = 48_000 * 2 * 60 * 10;
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal async Task<ApoAudioStatus> SendAsync(byte command, float[]? samples = null,
        string? endpoint = null, CancellationToken cancellationToken = default, int masterVolume = 100)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { await pipe.ConnectAsync(2500, timeout.Token).ConfigureAwait(false); }
            catch (TimeoutException error)
            {
                throw new InvalidOperationException("ScreenBridge microphone audio is not running. Repair ScreenBridge Setup to start its audio service.", error);
            }
            VerifyServer(pipe.SafePipeHandle);
            using var writer = new BinaryWriter(pipe, Encoding.UTF8, leaveOpen: true);
            writer.Write(Magic);
            writer.Write(command);
            if (command == 1)
            {
                if (samples is null || samples.Length == 0 || samples.Length > MaximumSamples || samples.Length % 2 != 0)
                    throw new InvalidDataException("Invalid soundboard sample count.");
                writer.Write(samples.Length);
                writer.Flush();
                var bytes = new byte[65536];
                for (int offset = 0; offset < samples.Length;)
                {
                    int count = Math.Min(bytes.Length / sizeof(float), samples.Length - offset);
                    Buffer.BlockCopy(samples, offset * sizeof(float), bytes, 0, count * sizeof(float));
                    await pipe.WriteAsync(bytes.AsMemory(0, count * sizeof(float)), timeout.Token).ConfigureAwait(false);
                    offset += count;
                }
            }
            else if (command == 3)
            {
                byte[] id = Encoding.UTF8.GetBytes(endpoint ?? string.Empty);
                if (id.Length > 256) throw new InvalidDataException("Invalid microphone endpoint length.");
                writer.Write(id.Length);
                writer.Write(id);
            }
            else if (command == 4)
            {
                if (masterVolume is < 0 or > 100) throw new InvalidDataException("Invalid soundboard master volume.");
                writer.Write(masterVolume);
            }
            writer.Flush();
            var lengthBytes = new byte[4];
            await pipe.ReadExactlyAsync(lengthBytes, timeout.Token).ConfigureAwait(false);
            int length = BitConverter.ToInt32(lengthBytes);
            if (length is <= 0 or > 16384) throw new InvalidDataException("Invalid microphone audio reply.");
            var reply = new byte[length];
            await pipe.ReadExactlyAsync(reply, timeout.Token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<ApoAudioStatus>(reply)
                ?? throw new InvalidDataException("Missing microphone audio status.");
        }
        finally { _gate.Release(); }
    }

    private void VerifyServer(SafePipeHandle pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe, out uint actual))
            throw new IOException("Could not identify the microphone audio service.");
        if (trustedTrialProcessId is int trial)
        {
            if (actual != trial) throw new IOException("The bounded audio trial process changed.");
            return;
        }
        nint manager = OpenSCManager(null, null, 1);
        if (manager == 0) throw new IOException("Could not query the microphone audio service.");
        try
        {
            nint service = OpenService(manager, "ScreenBridgeAudio", 4);
            if (service == 0) throw new IOException("ScreenBridge microphone audio is not installed. Repair ScreenBridge Setup.");
            try
            {
                if (!QueryServiceStatusEx(service, 0, out ServiceStatusProcess status,
                    Marshal.SizeOf<ServiceStatusProcess>(), out _) || status.CurrentState != 4
                    || status.ProcessId == 0 || status.ProcessId != actual)
                    throw new IOException("The microphone pipe is not owned by the running ScreenBridge audio service.");
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        internal uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode,
            ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenService(nint manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(nint service, int infoLevel,
        out ServiceStatusProcess status, int size, out int needed);
    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint handle);
}
