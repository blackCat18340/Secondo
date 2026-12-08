namespace Secondo.Audio;

internal interface ISoundboardOutputBus : IDisposable
{
    string DeviceId { get; }

    bool IsAvailable { get; }

    void AddClip(CachedAudioClip clip, float volume, string path);

    void StopClips(string path = "");

    bool IsPlaying(string path);
}
