namespace ScreenBridge.Audio;

internal interface ISoundboardOutputBus : IDisposable
{
    string DeviceId { get; }

    bool IsAvailable { get; }

    void AddClip(CachedAudioClip clip, float volume, string path);

    /// <summary>Stops one sound, or everything when the path is empty.</summary>
    void StopClips(string path = "");

    /// <summary>Whether this sound is still playing out, or any sound at
    /// all when the path is empty.</summary>
    bool IsPlaying(string path);
}
