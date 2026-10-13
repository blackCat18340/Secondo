using NAudio.Wave;
using ScreenBridge.Audio;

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
});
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
    MonitorDeviceId = "headphones",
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

TestOutputBus? hostOutput = null;
using var host = new SoundboardEngine((id, _) => hostOutput = new TestOutputBus(id));
await host.PlayAsync(playback with { MonitorDeviceId = string.Empty });
Check(hostOutput is { MicrophoneEnabled: false, MicrophoneChanges: 0 },
    "Android Host playback does not capture a second microphone");
File.Delete(clip);
Directory.Delete(fixtures);
Console.WriteLine("PASS: soundboard microphone lifecycle checks");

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
