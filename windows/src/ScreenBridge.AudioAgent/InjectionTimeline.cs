using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ScreenBridge.AudioAgent;

/// <summary>One clocked producer, independent readers in every recording graph.</summary>
internal sealed unsafe class InjectionTimeline : IDisposable
{
    internal const int Frames = 12000;
    internal const int HeaderBytes = 64;
    private const int Bytes = HeaderBytes + Frames * 2 * sizeof(float);
    private readonly SafeFileHandle _mapping;
    private readonly byte* _view;
    private readonly object _gate = new();
    private readonly List<Voice> _voices = [];
    private long _queuedBytes;
    private long _incomingBytes;
    private long _produced;
    private int _masterVolume = 100;
    private readonly float[] _block = new float[960];
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;

    internal InjectionTimeline()
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(
            "D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;LS)", 1, out nint descriptor, out _))
            throw new Win32Exception();
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            _mapping = CreateFileMapping(new nint(-1), ref attributes, 4, 0, Bytes,
                "Global\\ScreenBridge.MicApo.Inject.974E8C7F.v2");
            if (_mapping.IsInvalid) throw new Win32Exception();
        }
        finally { LocalFree(descriptor); }
        _view = (byte*)MapViewOfFile(_mapping, 6, 0, 0, Bytes);
        if (_view is null) { _mapping.Dispose(); throw new Win32Exception(); }
        Volatile.Write(ref At<int>(20), 0);
        At<int>(0) = 0x534A4E49;
        At<int>(4) = 2;
        At<int>(8) = 48000;
        At<int>(12) = 2;
        At<int>(16) = 10000;
        At<long>(24) = 0;
        At<long>(32) = 0;
        At<int>(40) = unchecked((int)Environment.TickCount64) | 1;
        At<long>(48) = Environment.TickCount64;
        At<long>(56) = 0;
        Volatile.Write(ref At<int>(20), 1);
        _pump = Task.Factory.StartNew(Pump, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private ref T At<T>(int offset) where T : unmanaged => ref *(T*)(_view + offset);
    internal long Produced => Interlocked.Read(ref _produced);
    internal long Consumed => Volatile.Read(ref At<long>(32));
    internal Task Completion => _pump;
    internal void SetMasterVolume(int percent)
    {
        if (percent is < 0 or > 100) throw new InvalidDataException("Invalid soundboard master volume.");
        // Scale only effects, before clipping. Microphone samples never
        // enter this producer and retain their original level in the APO.
        Volatile.Write(ref _masterVolume, percent);
    }

    internal IDisposable Reserve(int samples)
    {
        long bytes = (long)samples * sizeof(float);
        lock (_gate)
        {
            if (_voices.Count >= 32 || _queuedBytes + _incomingBytes + bytes > 256L * 1024 * 1024)
                throw new InvalidOperationException("The soundboard audio queue is full.");
            _incomingBytes += bytes;
        }
        return new Reservation(this, bytes);
    }

    private sealed class Reservation(InjectionTimeline owner, long bytes) : IDisposable
    {
        private int _disposed;
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) lock (owner._gate) owner._incomingBytes -= bytes; }
    }

    internal void SetTarget(string endpointId)
    {
        ulong hash = 14695981039346656037UL;
        if (endpointId.Length == 0) { Volatile.Write(ref At<long>(56), 0); return; }
        foreach (byte value in Guid.Parse(endpointId["{0.0.1.00000000}.".Length..]).ToByteArray())
            hash = unchecked((hash ^ value) * 1099511628211UL);
        Volatile.Write(ref At<long>(56), unchecked((long)hash));
    }

    internal void Add(float[] samples)
    {
        lock (_gate)
        {
            if (_voices.Count >= 32 || _queuedBytes + (long)samples.Length * 4 > 256L * 1024 * 1024)
                throw new InvalidOperationException("Too many soundboard clips are playing.");
            _voices.Add(new Voice(samples));
            _queuedBytes += (long)samples.Length * 4;
        }
    }

    internal void StopClips()
    {
        lock (_gate)
        {
            _voices.Clear();
            _queuedBytes = 0;
            // Existing readers observe the epoch and skip already queued audio.
            Volatile.Write(ref At<int>(40), unchecked(At<int>(40) + 1));
        }
    }

    private void Pump()
    {
        var clock = Stopwatch.StartNew();
        long emitted = 0;
        while (!_stop.IsCancellationRequested)
        {
            long target = (long)(clock.Elapsed.TotalSeconds * 48000);
            if (target - emitted < 480) { _stop.Token.WaitHandle.WaitOne(2); continue; }
            // A suspended machine resumes at the present, never replays its backlog.
            if (target - emitted > Frames) emitted = target - 480;
            Array.Clear(_block);
            float masterGain = Volatile.Read(ref _masterVolume) / 100f;
            lock (_gate)
            {
                for (int voiceIndex = _voices.Count - 1; voiceIndex >= 0; --voiceIndex)
                {
                    Voice voice = _voices[voiceIndex];
                    int count = Math.Min(_block.Length, voice.Samples.Length - voice.Offset);
                    for (int i = 0; i < count; ++i) _block[i] += voice.Samples[voice.Offset + i] * masterGain;
                    voice.Offset += count;
                    if (voice.Offset == voice.Samples.Length)
                    {
                        _queuedBytes -= (long)voice.Samples.Length * 4;
                        _voices.RemoveAt(voiceIndex);
                    }
                }
            }
            float* destination = (float*)(_view + HeaderBytes);
            for (int frame = 0; frame < 480; ++frame)
            {
                int slot = (int)((_produced + frame) % Frames) * 2;
                destination[slot] = Math.Clamp(_block[frame * 2], -1, 1);
                destination[slot + 1] = Math.Clamp(_block[frame * 2 + 1], -1, 1);
            }
            Thread.MemoryBarrier();
            Interlocked.Add(ref _produced, 480);
            Volatile.Write(ref At<long>(48), Environment.TickCount64);
            Volatile.Write(ref At<long>(24), _produced);
            emitted += 480;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _pump.GetAwaiter().GetResult(); }
        finally
        {
            Volatile.Write(ref At<int>(20), 0);
            UnmapViewOfFile((nint)_view);
            _mapping.Dispose();
            _stop.Dispose();
        }
    }

    private sealed class Voice(float[] samples) { internal float[] Samples = samples; internal int Offset; }
    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { public int Length; public nint Descriptor; public int Inherit; }
    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, uint revision, out nint descriptor, out uint length);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileMappingW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileMapping(nint file, ref SecurityAttributes security, uint protection, uint high, uint low, string name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint MapViewOfFile(SafeFileHandle mapping, uint access, uint high, uint low, nuint bytes);
    [DllImport("kernel32.dll")] private static extern bool UnmapViewOfFile(nint address);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint address);
}
