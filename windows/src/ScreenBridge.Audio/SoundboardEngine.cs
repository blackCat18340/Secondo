using NAudio.CoreAudioApi;

namespace ScreenBridge.Audio;

public sealed class SoundboardEngine : IDisposable
{
    private const long MaximumCacheBytes = 256L * 1024 * 1024;
    private readonly object _gate = new();
    private readonly Dictionary<string, ISoundboardOutputBus> _buses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, ISoundboardOutputBus> _createBus;
    private readonly Func<string> _defaultPlaybackDeviceId;
    private readonly ISoundboardInjection _injection;
    private readonly Func<int> _masterVolume;
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private long _cacheBytes;
    private int _disposed;

    public SoundboardEngine()
        : this(CreateOutputBus, AudioEndpointCatalog.DefaultPlaybackDeviceId, new ApoSoundboardInjection(), SoundboardDeviceStore.ReadMasterVolume) { }

    internal SoundboardEngine(Func<string, ISoundboardOutputBus> createBus,
        Func<string> defaultPlaybackDeviceId, ISoundboardInjection injection, Func<int>? masterVolume = null)
    {
        _createBus = createBus;
        _defaultPlaybackDeviceId = defaultPlaybackDeviceId;
        _injection = injection;
        _masterVolume = masterVolume ?? (() => 100);
    }

    public async Task PlayAsync(SoundboardPlaybackRequest request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        string path = Path.GetFullPath(request.FilePath);
        if (!File.Exists(path)) throw new FileNotFoundException("The selected soundboard file does not exist.", path);
        CachedAudioClip clip = await GetClipAsync(path, cancellationToken).ConfigureAwait(false);
        await _injection.SetMasterVolumeAsync(Math.Clamp(_masterVolume(), 0, 100), cancellationToken).ConfigureAwait(false);
        await _injection.PlayAsync(clip, request.Volume, cancellationToken).ConfigureAwait(false);
        // The microphone stays in Windows. Only effect PCM reaches this local
        // playback bus, resolved afresh to follow the system default output.
        string monitorId = _defaultPlaybackDeviceId();
        if (!string.IsNullOrWhiteSpace(monitorId)) GetBus(monitorId).AddClip(clip, request.Volume, path);
    }

    public Task<ApoAudioStatus> MicrophoneStatusAsync() => _injection.StatusAsync();
    public Task<ApoAudioStatus> ConfigureMicrophoneAsync(string endpointId) => _injection.ConfigureAsync(endpointId);
    internal Task SetMasterVolumeAsync(int percent, CancellationToken cancellationToken)
        => _injection.SetMasterVolumeAsync(percent, cancellationToken);

    public void StopAll()
    {
        _ = StopInjectionQuietlyAsync();
        lock (_gate) foreach (ISoundboardOutputBus bus in _buses.Values) bus.StopClips();
    }

    public bool IsPlaying(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string path = Path.GetFullPath(filePath);
        lock (_gate) return _buses.Values.Any(bus => bus.IsPlaying(path));
    }

    /// <summary>Stops one sound.</summary>
    /// <remarks>
    /// The local monitor bus mixes a clip per sound, so one of them can be
    /// taken out on its own. The microphone side cannot: the APO is handed a
    /// whole buffer per sound and its only stop command clears the lot. So
    /// the injection is stopped only when nothing else is left playing;
    /// while other sounds are still going, this sound plays out on the
    /// microphone even though it has stopped locally.
    /// </remarks>
    public void Stop(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) { StopAll(); return; }
        string path = Path.GetFullPath(filePath);
        bool othersPlaying;
        lock (_gate)
        {
            foreach (ISoundboardOutputBus bus in _buses.Values) bus.StopClips(path);
            othersPlaying = _buses.Values.Any(bus => bus.IsPlaying(string.Empty));
        }
        if (!othersPlaying) _ = StopInjectionQuietlyAsync();
    }

    private async Task StopInjectionQuietlyAsync()
    {
        try { await _injection.StopAsync().ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        lock (_gate)
        {
            foreach (ISoundboardOutputBus bus in _buses.Values) bus.Dispose();
            _buses.Clear();
            _cache.Clear();
            _cacheBytes = 0;
        }
    }

    private ISoundboardOutputBus GetBus(string deviceId)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_buses.TryGetValue(deviceId, out ISoundboardOutputBus? existing))
            {
                if (existing.IsAvailable) return existing;
                existing.Dispose();
                _buses.Remove(deviceId);
            }
            ISoundboardOutputBus bus = _createBus(deviceId);
            _buses.Add(deviceId, bus);
            return bus;
        }
    }

    private static ISoundboardOutputBus CreateOutputBus(string deviceId)
    {
        MMDevice device = AudioEndpointCatalog.ResolvePlaybackDevice(deviceId);
        try { return new SoundboardOutputBus(device); }
        catch { device.Dispose(); throw; }
    }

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
