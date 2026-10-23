namespace ScreenBridge.Audio;

public static class SoundboardAudio
{
    private static readonly Lazy<SoundboardEngine> Engine = new(
        static () => new SoundboardEngine(),
        LazyThreadSafetyMode.ExecutionAndPublication);

    static SoundboardAudio()
    {
        AppDomain.CurrentDomain.ProcessExit += static (_, _) =>
        {
            if (Engine.IsValueCreated)
            {
                Engine.Value.Dispose();
            }
        };
    }

    public static IReadOnlyList<AudioEndpoint> PlaybackDevices() =>
        AudioEndpointCatalog.PlaybackDevices();

    public static IReadOnlyList<AudioEndpoint> RecordingDevices() =>
        AudioEndpointCatalog.RecordingDevices();

    public static Task PlayAsync(
        SoundboardPlaybackRequest request,
        CancellationToken cancellationToken = default) =>
        Engine.Value.PlayAsync(request, cancellationToken);

    public static Task<ApoAudioStatus> MicrophoneStatusAsync() => Engine.Value.MicrophoneStatusAsync();

    public static Task<ApoAudioStatus> ConfigureMicrophoneAsync(string endpointId) => Engine.Value.ConfigureMicrophoneAsync(endpointId);
    public static async Task SetMasterVolumeAsync(int percent, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        percent = Math.Clamp(percent, 0, 100);
        SoundboardDeviceStore.SaveMasterVolume(percent);
        await Engine.Value.SetMasterVolumeAsync(percent, cancellationToken).ConfigureAwait(false);
    }

    public static bool IsPlaying(string filePath) =>
        Engine.IsValueCreated && Engine.Value.IsPlaying(filePath);

    /// <summary>Stops one sound. See <see cref="SoundboardEngine.Stop"/> for
    /// what the microphone side can and cannot do.</summary>
    public static void Stop(string filePath)
    {
        if (Engine.IsValueCreated)
        {
            Engine.Value.Stop(filePath);
        }
    }

    public static void StopAll()
    {
        if (Engine.IsValueCreated)
        {
            Engine.Value.StopAll();
        }
    }

}
