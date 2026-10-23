using NAudio.Wave;
using ScreenBridge.Audio;
using System.Text.Json;

if (args.Length >= 2 && args[^2] == "--trial-pid")
{
    LiveMicrophoneDemo.TrustedTrialProcessId = int.Parse(args[^1]);
    args = args[..^2];
}
try
{
    if (await LiveMicrophoneDemo.RunAsync(args)) return;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    Environment.ExitCode = 1;
    return;
}

if (args.Length == 3 && args[0] == "--live-tone")
{
    string evidence = Path.GetFullPath(args[1]);
    Directory.CreateDirectory(evidence);
    string tonePath = Path.Combine(evidence, "tone.wav");
    var samples = new float[48000 * 2 * 2];
    for (int frame = 0; frame < samples.Length / 2; ++frame)
        samples[frame * 2] = samples[frame * 2 + 1] = (float)(0.25 * Math.Sin(frame * 2 * Math.PI * 440 / 48000));
    using (var writer = new WaveFileWriter(tonePath, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
        writer.WriteSamples(samples, 0, samples.Length);
    var injection = new ApoSoundboardInjection(LiveMicrophoneDemo.TrustedTrialProcessId);
    ApoAudioStatus before = await injection.ConfigureAsync(args[2]);
    if (!before.Attached || !before.Available) throw new InvalidOperationException(before.Error);
    // No speaker monitoring in this evidence run: an acoustic echo cannot
    // masquerade as successful injection into the original microphone.
    using var live = new SoundboardEngine(_ => throw new Exception("Unexpected monitor"), () => "", injection);
    await live.PlayAsync(new SoundboardPlaybackRequest { FilePath = tonePath, Volume = 1 });
    await Task.Delay(2300);
    ApoAudioStatus after = await injection.StatusAsync();
    await injection.StopAsync();
    await File.WriteAllTextAsync(Path.Combine(evidence, "playback.json"), JsonSerializer.Serialize(
        new { Before = before, After = after, ToneFrequency = 440, ToneAmplitude = 0.25, MonitorPlayback = false, AudioRecorded = false },
        new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine(JsonSerializer.Serialize(after));
    return;
}

ApoRegistrationChecks.Run();

string fixtures = Path.Combine(Path.GetTempPath(), "ScreenBridge-AudioCheck", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixtures);
string clip = Path.Combine(fixtures, "clip.wav");
using (var writer = new WaveFileWriter(clip, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
    writer.WriteSamples(Enumerable.Repeat(0.4f, 960).ToArray(), 0, 960);

string defaultPlayback = "headphones";
var buses = new List<TestOutputBus>();
var fixtureInjection = new TestInjection();
using var engine = new SoundboardEngine(id =>
{
    var bus = new TestOutputBus(id);
    buses.Add(bus);
    return bus;
}, () => defaultPlayback, fixtureInjection);
Check(buses.Count == 0 && fixtureInjection.PlayCount == 0 && fixtureInjection.ConfiguredEndpoint == "",
    "Starting the soundboard opens no audio stream and does not reconfigure the microphone");
await engine.ConfigureMicrophoneAsync("original-mic");
Check(fixtureInjection.ConfiguredEndpoint == "original-mic" && buses.Count == 0,
    "Choosing the original microphone configures only the APO service");
var request = new SoundboardPlaybackRequest { FilePath = clip, Volume = 0.5f };
await engine.PlayAsync(request);
await engine.PlayAsync(request);
Check(fixtureInjection.PlayCount == 2 && fixtureInjection.LastSampleCount == 960 && fixtureInjection.LastVolume == 0.5f,
    "Decoded effect PCM and volume reach the microphone injection service");
Check(buses.Count == 1 && buses[0].ClipCount == 2,
    "Local playback sends only effects to the Windows default output");
defaultPlayback = "speakers";
await engine.PlayAsync(request);
Check(buses.Count == 2 && buses[1].Id == "speakers" && buses[1].ClipCount == 1,
    "The next effect follows a changed Windows default output");
defaultPlayback = "SPEAKERS";
await engine.PlayAsync(request);
Check(buses.Count == 2 && buses[1].ClipCount == 2,
    "Case differences in endpoint IDs do not create duplicate playback");
fixtureInjection.Ready = false;
try { await engine.PlayAsync(request); throw new Exception("Expected fixtureInjection failure"); }
catch (InvalidOperationException)
{
    Check(buses[1].ClipCount == 2, "Unavailable injection fails before a misleading local-only playback");
}
fixtureInjection.Ready = true;
defaultPlayback = "";
int priorPlayCount = fixtureInjection.PlayCount;
await engine.PlayAsync(request);
Check(fixtureInjection.PlayCount == priorPlayCount + 1 && buses.Count == 2,
    "A missing local output does not interrupt microphone injection");
defaultPlayback = "speakers";
buses[1].IsAvailable = false;
await engine.PlayAsync(request);
Check(buses.Count == 3 && buses[1].Disposed && buses[2].ClipCount == 1,
    "A disconnected playback device is recreated without touching microphone audio");
// One sound stops without taking the rest with it. The preconditions
// matter: both have to be playing first, or the check passes on an empty
// bus and proves nothing.
string second = Path.Combine(fixtures, "other.wav");
using (var writer = new WaveFileWriter(second, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
    writer.WriteSamples(Enumerable.Repeat(0.2f, 960).ToArray(), 0, 960);
defaultPlayback = "stoproom";
await engine.PlayAsync(new SoundboardPlaybackRequest { FilePath = clip, Volume = 1 });
await engine.PlayAsync(new SoundboardPlaybackRequest { FilePath = second, Volume = 1 });
TestOutputBus room = buses.Last();
Check(room.Id == "stoproom" && room.ClipCount == 2
    && engine.IsPlaying(clip) && engine.IsPlaying(second),
    "Two sounds really are playing before one of them is stopped");
fixtureInjection.Stopped = false;
engine.Stop(clip);
Check(!engine.IsPlaying(clip) && engine.IsPlaying(second) && room.ClipCount == 1,
    "Stopping one sound leaves the others playing");
Check(!fixtureInjection.Stopped,
    "The microphone keeps running while another sound is still going");
engine.Stop(second);
await Task.Delay(50);
Check(!engine.IsPlaying(second) && room.ClipCount == 0 && fixtureInjection.Stopped,
    "Stopping the last sound stops the microphone injection too");
File.Delete(second);
engine.StopAll();
Check(fixtureInjection.Stopped && buses.All(bus => bus.ClipCount == 0),
    "Stop clears injected effects and local playback together");
engine.Dispose();
Check(buses.All(bus => bus.Disposed), "App shutdown releases local playback streams");
SoundboardDeviceSettings migrated = JsonSerializer.Deserialize<SoundboardDeviceSettings>(
    "{\"microphone\":\"original-mic\",\"output\":\"retired-route\",\"mixMicrophone\":true,\"microphoneVolume\":100}")!;
Check(JsonSerializer.Serialize(migrated) == "{\"microphone\":\"original-mic\",\"masterVolume\":100}",
    "Old routing fields are discarded while preserving the original microphone and original master level");
await MasterVolumeChecks.RunAsync(fixtures, clip);
File.Delete(clip);
Directory.Delete(fixtures);
Console.WriteLine("PASS: original-microphone APO routing checks");

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
    Console.WriteLine($"PASS: {description}");
}

sealed class TestOutputBus(string id) : ISoundboardOutputBus
{
    public string Id { get; } = id;
    public string DeviceId => Id;
    public bool IsAvailable { get; set; } = true;
    public int ClipCount { get; private set; }
    public bool Disposed { get; private set; }
    public void AddClip(CachedAudioClip clip, float volume, string path)
    {
        ClipCount++;
        Playing.Add(path);
    }

    public bool IsPlaying(string path) =>
        path.Length == 0 ? Playing.Count > 0 : Playing.Contains(path);

    public void StopClips(string path = "")
    {
        if (path.Length == 0) { ClipCount = 0; Playing.Clear(); return; }
        if (Playing.Remove(path)) ClipCount = Math.Max(0, ClipCount - 1);
    }

    internal HashSet<string> Playing { get; } = new(StringComparer.OrdinalIgnoreCase);
    public void Dispose() { Disposed = true; ClipCount = 0; }
}

sealed class TestInjection : ISoundboardInjection
{
    public int MasterVolume = 100;
    public Task SetMasterVolumeAsync(int percent, CancellationToken cancellationToken = default)
    { MasterVolume = percent; return Task.CompletedTask; }
    public string ConfiguredEndpoint = "";
    public int PlayCount;
    public int LastSampleCount;
    public float LastVolume;
    public bool Ready = true;
    public bool Stopped;
    public Task PlayAsync(CachedAudioClip clip, float volume, CancellationToken cancellationToken)
    {
        if (!Ready) throw new InvalidOperationException("Unavailable original microphone");
        PlayCount++;
        LastSampleCount = clip.Samples.Length;
        LastVolume = volume;
        return Task.CompletedTask;
    }
    public Task<ApoAudioStatus> ConfigureAsync(string id) { ConfiguredEndpoint = id; return StatusAsync(); }
    public Task<ApoAudioStatus> StatusAsync() => Task.FromResult(new ApoAudioStatus(true, Ready, ConfiguredEndpoint, "FIFINE", null, 0, 0, 0));
    public Task StopAsync() { Stopped = true; return Task.CompletedTask; }
}
