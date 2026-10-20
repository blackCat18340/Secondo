using NAudio.Wave;
using ScreenBridge.Audio;
using System.Text.Json;

string fixtures = Path.Combine(Path.GetTempPath(), "ScreenBridge-AudioCheck", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixtures);
string clip = Path.Combine(fixtures, "clip.wav");
using (var writer = new WaveFileWriter(clip, WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2)))
{
    writer.WriteSamples(new float[960], 0, 960);
}

var buses = new List<TestOutputBus>();
using var engine = new SoundboardEngine((id, _) =>
{
    var bus = new TestOutputBus(id);
    buses.Add(bus);
    return bus;
}, () => "headphones");
var settings = new SoundboardDeviceSettings
{
    OutputDeviceId = "cable",
    MixMicrophone = true,
    MicrophoneDeviceId = "physical-mic",
    MicrophoneVolume = 100,
};
engine.ApplyMicrophoneBridge(settings);
TestOutputBus output = buses.Single();
Check(output.MicrophoneEnabled, "Voice bridge starts before any clip");
var playback = new SoundboardPlaybackRequest
{
    FilePath = clip,
    OutputDeviceId = settings.OutputDeviceId,
};
await engine.PlayAsync(playback);
await engine.PlayAsync(playback);
Check(output.MicrophoneEnabled && output.MicrophoneChanges == 1,
    "Playing and previewing clips leave the continuous microphone untouched");
Check(output.ClipCount == 2 && output.LastClipSampleCount == 960,
    "Both clips are decoded and routed to the soundboard output");
TestOutputBus monitor = buses.Single(bus => bus.Id == "headphones");
Check(!monitor.MicrophoneEnabled && monitor.MicrophoneChanges == 0 && monitor.ClipCount == 2,
    "Monitor receives clips but not a duplicate microphone");
engine.StopAll();
Check(output.MicrophoneEnabled && output.ClipCount == 0 && monitor.ClipCount == 0,
    "Stop all sounds leaves voice connected");
settings.OutputDeviceId = "second-cable";
engine.ApplyMicrophoneBridge(settings);
TestOutputBus second = buses.Single(bus => bus.Id == "second-cable");
Check(!output.MicrophoneEnabled && second.MicrophoneEnabled,
    "Changing output moves the bridge instead of duplicating it");
second.IsAvailable = false;
await engine.PlayAsync(playback with { OutputDeviceId = "second-cable" });
TestOutputBus recovered = buses.Last();
Check(second.Disposed && recovered.MicrophoneEnabled && recovered.ClipCount == 1,
    "Recreated output restores the microphone bridge");
settings.MixMicrophone = false;
engine.ApplyMicrophoneBridge(settings);
await engine.PlayAsync(playback with { OutputDeviceId = "second-cable" });
Check(!recovered.MicrophoneEnabled,
    "An explicit microphone-off setting survives subsequent playback");
settings.MixMicrophone = true;
engine.ApplyMicrophoneBridge(settings);
settings.OutputDeviceId = "broken-cable";
try
{
    engine.ApplyMicrophoneBridge(settings);
    throw new Exception("Expected unavailable microphone error");
}
catch (InvalidOperationException)
{
    Check(recovered.MicrophoneEnabled, "Failed route change preserves the working microphone bridge");
}
engine.Dispose();
Check(buses.All(bus => bus.Disposed), "App shutdown disposes all audio buses");

var hostBuses = new List<TestOutputBus>();
using var host = new SoundboardEngine((id, _) =>
{
    var bus = new TestOutputBus(id);
    hostBuses.Add(bus);
    return bus;
}, () => "headphones");
await host.PlayAsync(playback);
Check(hostBuses.Count == 2 && hostBuses.All(bus => !bus.MicrophoneEnabled && bus.MicrophoneChanges == 0),
    "Android Host playback does not capture a second microphone");

string defaultDevice = "speakers";
var routedBuses = new List<TestOutputBus>();
using var routing = new SoundboardEngine((id, _) =>
{
    var bus = new TestOutputBus(id.Length > 0 ? id : "cable");
    routedBuses.Add(bus);
    return bus;
}, () => defaultDevice);
await routing.PlayAsync(playback);
TestOutputBus speakers = routedBuses.Single(bus => bus.Id == "speakers");
Check(speakers.ClipCount == 1 && !speakers.MicrophoneEnabled,
    "Sound monitoring uses the Windows default playback device without a setting");
defaultDevice = "headphones";
await routing.PlayAsync(playback);
TestOutputBus headphones = routedBuses.Single(bus => bus.Id == "headphones");
Check(headphones.ClipCount == 1 && speakers.ClipCount == 1,
    "The next sound follows a changed Windows default instead of a cached endpoint");
defaultDevice = "CABLE";
await routing.PlayAsync(playback);
TestOutputBus cable = routedBuses.Single(bus => bus.Id == "cable");
Check(cable.ClipCount == 3 && routedBuses.Count == 3,
    "An output that is already the Windows default plays once, including case-insensitive endpoint IDs");
await routing.PlayAsync(playback with { OutputDeviceId = string.Empty });
Check(routedBuses.Last().Id == "cable" && routedBuses.Last().ClipCount == 1 && routedBuses.Count == 4,
    "The resolved virtual cable is not monitored twice when it is also the default endpoint");
defaultDevice = string.Empty;
await routing.PlayAsync(playback);
Check(cable.ClipCount == 4 && routedBuses.Count == 4,
    "A missing Windows default leaves the chosen soundboard output working");
SoundboardDeviceSettings legacy = JsonSerializer.Deserialize<SoundboardDeviceSettings>(
    "{\"output\":\"cable\",\"monitor\":\"old-headphones\",\"mixMicrophone\":false}")!;
Check(legacy.OutputDeviceId == "cable" && !legacy.MixMicrophone
    && !JsonSerializer.Serialize(legacy).Contains("\"monitor\"", StringComparison.Ordinal),
    "Legacy monitor selection is ignored without changing output or microphone preferences");
File.Delete(clip);
Directory.Delete(fixtures);
Console.WriteLine("PASS: soundboard routing and microphone lifecycle checks");

static void Check(bool condition, string description)
{
    if (!condition)
    {
        throw new Exception(description);
    }
    Console.WriteLine($"PASS: {description}");
}

sealed class TestOutputBus(string id) : ISoundboardOutputBus
{
    public string Id { get; } = id;
    public string DeviceId => Id;
    public bool IsAvailable { get; set; } = true;
    public bool MicrophoneEnabled { get; private set; }
    public int MicrophoneChanges { get; private set; }
    public int ClipCount { get; private set; }
    public int LastClipSampleCount { get; private set; }
    public bool Disposed { get; private set; }

    public void ConfigureMicrophone(bool enabled, string deviceId, float volume)
    {
        if (enabled && Id == "broken-cable")
        {
            throw new InvalidOperationException("Unavailable microphone");
        }
        MicrophoneEnabled = enabled;
        MicrophoneChanges++;
    }

    public void AddClip(CachedAudioClip audio, float volume)
    {
        ClipCount++;
        LastClipSampleCount = audio.Samples.Length;
    }

    public void StopClips() => ClipCount = 0;

    public void Dispose()
    {
        Disposed = true;
        MicrophoneEnabled = false;
    }
}
