namespace ScreenBridge.Audio;

internal interface ISoundboardOutputBus : IDisposable
{
    string DeviceId { get; }

    bool IsAvailable { get; }

    void AddClip(CachedAudioClip clip, float volume);

    void ConfigureMicrophone(bool enabled, string deviceId, float volume);

    void StopClips();
}
