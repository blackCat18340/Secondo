using System.Text.Json;
using ScreenBridge.Audio;

internal static class MasterVolumeChecks
{
    internal static async Task RunAsync(string fixtures, string clip)
    {
        string settingsPath = Path.Combine(fixtures, "soundboard.json");
        SoundboardDeviceStore.TargetPath = settingsPath;
        SoundboardDeviceStore.Save(new() { MicrophoneDeviceId = "original-mic", MasterVolume = 50 });
        Check(SoundboardDeviceStore.ReadMasterVolume() == 50 && SoundboardDeviceStore.Load().MicrophoneDeviceId == "original-mic",
            "Master volume persists with the original microphone choice");
        var injected = new TestInjection();
        using var engine = new SoundboardEngine(_ => new TestOutputBus("fixture"), () => "", injected, SoundboardDeviceStore.ReadMasterVolume);
        await engine.PlayAsync(new() { FilePath = clip, Volume = 1.5f });
        Check(injected.MasterVolume == 50 && injected.LastVolume == 1.5f,
            "The master level and per-key level reach injection independently without double scaling");
        injected.MasterVolume = 100;
        await engine.PlayAsync(new() { FilePath = clip, Volume = 1.5f });
        Check(injected.MasterVolume == 50, "Playback reapplies the saved master after an audio service restart");

        var source = new ClipSampleProvider(CachedAudioClip.Load(clip), 1.5f);
        var master = new SoundboardMasterVolumeSampleProvider(source, () => SoundboardDeviceStore.CachedMasterGain);
        var samples = new float[32];
        master.Read(samples);
        Check(samples.All(value => Math.Abs(value - 0.3f) < 0.00001f),
            "A 150 percent key at 50 percent master produces 75 percent original effect level");
        SoundboardDeviceStore.SaveMasterVolume(0);
        master.Read(samples);
        Check(samples.All(value => value == 0), "Master mute silences an already-playing effect");
        SoundboardDeviceStore.SaveMasterVolume(100);
        master.Read(samples);
        Check(samples.All(value => Math.Abs(value - 0.6f) < 0.00001f),
            "Restoring master volume continues the same effect without restarting its playhead");
        Check(SoundboardDeviceStore.Load().MicrophoneDeviceId == "original-mic", "Master changes preserve the selected microphone");
        SoundboardDeviceStore.SaveMasterVolume(999);
        Check(SoundboardDeviceStore.ReadMasterVolume() == 100, "Master volume cannot exceed 100 percent");
        SoundboardDeviceStore.SaveMasterVolume(-1);
        Check(SoundboardDeviceStore.ReadMasterVolume() == 0, "Master volume cannot be negative");

        // Simulate the other app process saving the shared file atomically.
        string external = settingsPath + ".external";
        await File.WriteAllTextAsync(external, JsonSerializer.Serialize(new SoundboardDeviceSettings { MicrophoneDeviceId = "original-mic", MasterVolume = 25 }));
        File.Move(external, settingsPath, true);
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (Math.Abs(SoundboardDeviceStore.CachedMasterGain - 0.25f) > 0.00001f && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        master.Read(samples);
        Check(samples.All(value => Math.Abs(value - 0.15f) < 0.00001f),
            "An external master change updates active local playback through the settings watcher");
        await File.WriteAllTextAsync(external, "{invalid");
        File.Move(external, settingsPath, true);
        await Task.Delay(100);
        Check(SoundboardDeviceStore.ReadMasterVolume() == 25, "An incomplete settings file cannot jump the active master level");
        File.Delete(settingsPath);
    }

    private static void Check(bool passed, string label)
    {
        if (!passed) throw new InvalidOperationException(label);
        Console.WriteLine("PASS: " + label);
    }
}
