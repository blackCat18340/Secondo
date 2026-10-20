using NAudio.CoreAudioApi;

namespace ScreenBridge.Audio;

public sealed class SoundboardEngine : IDisposable
{
    private const long MaximumCacheBytes = 256L * 1024 * 1024;

    private readonly object _gate = new();
    private readonly Dictionary<string, ISoundboardOutputBus> _buses =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, bool, ISoundboardOutputBus> _createBus;
    private readonly Func<string> _defaultPlaybackDeviceId;
    private readonly Dictionary<string, CacheEntry> _cache =
        new(StringComparer.OrdinalIgnoreCase);
    private long _cacheBytes;
    private int _disposed;
    private MicrophoneBridge? _microphoneBridge;
    private ISoundboardOutputBus? _microphoneBus;

    public SoundboardEngine()
        : this(CreateOutputBus, AudioEndpointCatalog.DefaultPlaybackDeviceId)
    {
    }

    internal SoundboardEngine(Func<string, bool, ISoundboardOutputBus> createBus,
        Func<string> defaultPlaybackDeviceId)
    {
        _createBus = createBus;
        _defaultPlaybackDeviceId = defaultPlaybackDeviceId;
    }

    public async Task PlayAsync(
        SoundboardPlaybackRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        string path = Path.GetFullPath(request.FilePath);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                "The selected soundboard file does not exist.",
                path);
        }

        CachedAudioClip clip = await GetClipAsync(path, cancellationToken)
            .ConfigureAwait(false);
        ISoundboardOutputBus output = GetBus(
            request.OutputDeviceId,
            requireVirtualCable: true);
        output.AddClip(clip, request.Volume);

        // Resolve on every playback: a cached "default" bus would stay bound
        // to the previous speakers after Windows changes its default device.
        string monitorDeviceId = _defaultPlaybackDeviceId();
        if (!string.IsNullOrWhiteSpace(monitorDeviceId)
            && !string.Equals(
                monitorDeviceId,
                output.DeviceId,
                StringComparison.OrdinalIgnoreCase))
        {
            ISoundboardOutputBus monitor = GetBus(
                monitorDeviceId,
                requireVirtualCable: false);
            monitor.AddClip(clip, request.Volume);
        }
    }

    /// <summary>
    /// Keeps the microphone flowing into the output whether or not a clip is
    /// playing. Without it the cable carries nothing until the first sound
    /// key is pressed, so a voice app listening to the cable hears silence
    /// and the person appears muted until they happen to play something.
    /// </summary>
    public void ApplyMicrophoneBridge(SoundboardDeviceSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (!settings.MixMicrophone)
            {
                _microphoneBus?.ConfigureMicrophone(false, string.Empty, 0);
                _microphoneBus = null;
                _microphoneBridge = null;
                return;
            }
            ISoundboardOutputBus output = GetBus(
                settings.OutputDeviceId,
                requireVirtualCable: true);
            float volume = (float)(settings.MicrophoneVolume / 100);
            output.ConfigureMicrophone(true, settings.MicrophoneDeviceId, volume);
            if (_microphoneBus != null && !ReferenceEquals(output, _microphoneBus))
            {
                _microphoneBus.ConfigureMicrophone(false, string.Empty, 0);
            }
            _microphoneBus = output;
            _microphoneBridge = new MicrophoneBridge(
                BusKey(settings.OutputDeviceId, true),
                settings.MicrophoneDeviceId,
                volume);
        }
    }

    public void StopAll()
    {
        lock (_gate)
        {
            foreach (ISoundboardOutputBus bus in _buses.Values)
            {
                bus.StopClips();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        lock (_gate)
        {
            foreach (ISoundboardOutputBus bus in _buses.Values)
            {
                bus.Dispose();
            }
            _buses.Clear();
            _cache.Clear();
            _cacheBytes = 0;
            _microphoneBus = null;
            _microphoneBridge = null;
        }
    }

    private ISoundboardOutputBus GetBus(
        string deviceId,
        bool requireVirtualCable)
    {
        string key = BusKey(deviceId, requireVirtualCable);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_buses.TryGetValue(key, out ISoundboardOutputBus? existing))
            {
                if (existing.IsAvailable)
                {
                    return existing;
                }
                existing.Dispose();
                _buses.Remove(key);
                if (ReferenceEquals(existing, _microphoneBus))
                {
                    _microphoneBus = null;
                }
            }
            ISoundboardOutputBus bus = _createBus(deviceId, requireVirtualCable);
            try
            {
                if (_microphoneBridge is { } bridge
                    && bridge.OutputKey.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    bus.ConfigureMicrophone(true, bridge.DeviceId, bridge.Volume);
                    _microphoneBus = bus;
                }
                _buses.Add(key, bus);
                return bus;
            }
            catch
            {
                bus.Dispose();
                throw;
            }
        }
    }

    private static string BusKey(string deviceId, bool requireVirtualCable) =>
        string.IsNullOrWhiteSpace(deviceId)
            ? requireVirtualCable ? "@virtual-cable" : "@default"
            : deviceId;

    private static ISoundboardOutputBus CreateOutputBus(
        string deviceId,
        bool requireVirtualCable)
    {
        MMDevice device = AudioEndpointCatalog.ResolvePlaybackDevice(
            deviceId,
            requireVirtualCable);
        try
        {
            return new SoundboardOutputBus(device);
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    private sealed record MicrophoneBridge(string OutputKey, string DeviceId, float Volume);

    private async Task<CachedAudioClip> GetClipAsync(
        string path,
        CancellationToken cancellationToken)
    {
        DateTime writeTime = File.GetLastWriteTimeUtc(path);
        lock (_gate)
        {
            if (_cache.TryGetValue(path, out CacheEntry? cached)
                && cached.LastWriteTimeUtc == writeTime)
            {
                cached.LastUsedUtc = DateTime.UtcNow;
                return cached.Clip;
            }
        }

        CachedAudioClip loaded = await Task.Run(
            () => CachedAudioClip.Load(path),
            cancellationToken).ConfigureAwait(false);
        long bytes = checked((long)loaded.Samples.Length * sizeof(float));
        lock (_gate)
        {
            if (_cache.Remove(path, out CacheEntry? previous))
            {
                _cacheBytes -= previous.ByteCount;
            }
            _cache[path] = new CacheEntry(
                loaded,
                writeTime,
                DateTime.UtcNow,
                bytes);
            _cacheBytes += bytes;
            TrimCache(path);
        }
        return loaded;
    }

    private void TrimCache(string protectedPath)
    {
        while (_cacheBytes > MaximumCacheBytes && _cache.Count > 1)
        {
            KeyValuePair<string, CacheEntry> oldest = _cache
                .Where(entry => !entry.Key.Equals(
                    protectedPath,
                    StringComparison.OrdinalIgnoreCase))
                .OrderBy(static entry => entry.Value.LastUsedUtc)
                .First();
            _cache.Remove(oldest.Key);
            _cacheBytes -= oldest.Value.ByteCount;
        }
    }

    private sealed class CacheEntry(
        CachedAudioClip clip,
        DateTime lastWriteTimeUtc,
        DateTime lastUsedUtc,
        long byteCount)
    {
        internal CachedAudioClip Clip { get; } = clip;

        internal DateTime LastWriteTimeUtc { get; } = lastWriteTimeUtc;

        internal DateTime LastUsedUtc { get; set; } = lastUsedUtc;

        internal long ByteCount { get; } = byteCount;
    }
}
