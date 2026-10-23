namespace ScreenBridge.Audio;

internal interface ISoundboardInjection
{
    Task PlayAsync(CachedAudioClip clip, float volume, CancellationToken cancellationToken);
    Task<ApoAudioStatus> ConfigureAsync(string originalMicrophoneId);
    Task<ApoAudioStatus> StatusAsync();
    Task StopAsync();
    Task SetMasterVolumeAsync(int percent, CancellationToken cancellationToken = default);
}

internal sealed class ApoSoundboardInjection(int? trustedTrialProcessId = null) : ISoundboardInjection
{
    private readonly ApoAudioClient _client = new(trustedTrialProcessId);
    public async Task PlayAsync(CachedAudioClip clip, float volume, CancellationToken cancellationToken)
    {
        float level = float.IsFinite(volume) ? Math.Clamp(volume, 0, 2) : 0;
        float[] samples = clip.Samples;
        if (level != 1)
        {
            samples = new float[clip.Samples.Length];
            for (int i = 0; i < samples.Length; ++i) samples[i] = clip.Samples[i] * level;
        }
        ApoAudioStatus status = await _client.SendAsync(1, samples, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!status.Available || !status.Attached)
            throw new InvalidOperationException(status.Error ?? "The original microphone soundboard is unavailable.");
    }
    public Task<ApoAudioStatus> ConfigureAsync(string originalMicrophoneId) => _client.SendAsync(3, endpoint: originalMicrophoneId);
    public Task<ApoAudioStatus> StatusAsync() => _client.SendAsync(0);
    public async Task StopAsync() => _ = await _client.SendAsync(2).ConfigureAwait(false);
    public async Task SetMasterVolumeAsync(int percent, CancellationToken cancellationToken = default)
    {
        ApoAudioStatus status = await _client.SendAsync(4, cancellationToken: cancellationToken, masterVolume: percent).ConfigureAwait(false);
        if (!status.Available) throw new InvalidOperationException(status.Error ?? "Soundboard master volume is unavailable.");
    }
}
