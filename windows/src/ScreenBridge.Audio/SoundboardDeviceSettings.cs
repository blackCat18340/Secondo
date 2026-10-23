using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenBridge.Audio;

/// <summary>
/// Computer-local microphone and effect volume settings, not exported in decks.
/// Effects are injected by the original microphone's APO; local playback follows Windows.
/// </summary>
public sealed class SoundboardDeviceSettings
{
    [JsonPropertyName("microphone")]
    public string MicrophoneDeviceId { get; set; } = string.Empty;
    private int _masterVolume = 100;
    [JsonPropertyName("masterVolume")]
    public int MasterVolume { get => _masterVolume; set => _masterVolume = Math.Clamp(value, 0, 100); }
}

public static class SoundboardDeviceStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Format =
        new() { WriteIndented = true };
    private static readonly Lazy<MasterVolumeCache> MasterCache = new(() => new());
    internal static string? TargetPath { get; set; }

    private static string Path => TargetPath ??
        System.IO.Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "ScreenBridge",
            "soundboard.json");

    public static SoundboardDeviceSettings Load()
    {
        lock (Gate)
        {
            try
            {
                string path = Path;
                SoundboardDeviceSettings settings = File.Exists(path)
                    ? JsonSerializer.Deserialize<SoundboardDeviceSettings>(
                        File.ReadAllText(path)) ?? new SoundboardDeviceSettings()
                    : new SoundboardDeviceSettings();
                if (MasterCache.IsValueCreated) MasterCache.Value.Set(settings.MasterVolume);
                return settings;
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException
                    or JsonException)
            {
                return new SoundboardDeviceSettings();
            }
        }
    }

    public static void Save(SoundboardDeviceSettings settings)
    {
        lock (Gate)
        {
            string path = Path;
            Directory.CreateDirectory(
                System.IO.Path.GetDirectoryName(path)!);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Format));
                File.Move(temporary, path, true);
                if (MasterCache.IsValueCreated) MasterCache.Value.Set(settings.MasterVolume);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
    internal static int ReadMasterVolume()
    {
        _ = MasterCache.Value;
        _ = Load();
        return MasterCache.Value.Percent;
    }
    internal static float CachedMasterGain => MasterCache.Value.Gain;
    internal static void SaveMasterVolume(int percent)
    {
        lock (Gate)
        {
            SoundboardDeviceSettings settings = Load();
            settings.MasterVolume = percent;
            Save(settings);
        }
    }
    // App and Host share the user's file. Watch outside the audio thread;
    // active playback reads only this atomic cached gain.
    private sealed class MasterVolumeCache
    {
        private int _percent = 100;
        private readonly FileSystemWatcher _watcher;
        internal MasterVolumeCache()
        {
            string folder = System.IO.Path.GetDirectoryName(Path)!;
            Directory.CreateDirectory(folder);
            Set(Load().MasterVolume);
            _watcher = new(folder, System.IO.Path.GetFileName(Path))
            { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            _watcher.Changed += Reload;
            _watcher.Created += Reload;
            _watcher.Deleted += Reload;
            _watcher.Renamed += Reload;
            _watcher.EnableRaisingEvents = true;
        }
        internal int Percent => Volatile.Read(ref _percent);
        internal float Gain => Percent / 100f;
        internal void Set(int percent) => Volatile.Write(ref _percent, Math.Clamp(percent, 0, 100));
        private void Reload(object sender, FileSystemEventArgs args) { _ = Load(); }
    }
}
