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

    /// <summary>
    /// Starts or stops the always-on microphone bridge. A missing cable is an
    /// ordinary state, not an error, so this reports failure rather than
    /// throwing at startup.
    /// </summary>
    public static bool ApplyMicrophoneBridge(SoundboardDeviceSettings settings)
    {
        try
        {
            Engine.Value.ApplyMicrophoneBridge(settings);
            return true;
        }
        catch (Exception error) when (
            error is InvalidOperationException
                or System.Runtime.InteropServices.COMException
                or NotSupportedException)
        {
            return false;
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
