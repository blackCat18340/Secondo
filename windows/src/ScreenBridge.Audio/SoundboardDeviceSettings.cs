using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenBridge.Audio;

/// <summary>
/// Where the soundboard sends audio on THIS machine. Deliberately not part of
/// a deck layout: endpoint ids name devices plugged into one computer, so a
/// layout carrying them would break the moment it is exported, and a deck of
/// ten sound keys pointing at ten different outputs is undebuggable. One
/// setting for the whole sound library instead.
/// </summary>
public sealed class SoundboardDeviceSettings
{
    [JsonPropertyName("output")]
    public string OutputDeviceId { get; set; } = string.Empty;

    [JsonPropertyName("monitor")]
    public string MonitorDeviceId { get; set; } = string.Empty;

    [JsonPropertyName("mixMicrophone")]
    public bool MixMicrophone { get; set; } = true;

    [JsonPropertyName("microphone")]
    public string MicrophoneDeviceId { get; set; } = string.Empty;

    [JsonPropertyName("microphoneVolume")]
    public double MicrophoneVolume { get; set; } = 100;

    /// <summary>
    /// True once the user has chosen an output, so a cable installed later is
    /// picked up automatically without overriding a deliberate choice.
    /// </summary>
    [JsonPropertyName("chosen")]
    public bool OutputChosen { get; set; }
}

public static class SoundboardDeviceStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Format =
        new() { WriteIndented = true };

    private static string Path =>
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
                return WithCableDefault(settings);
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException
                    or JsonException)
            {
                return WithCableDefault(new SoundboardDeviceSettings());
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
            File.WriteAllText(
                path,
                JsonSerializer.Serialize(settings, Format));
        }
    }

    /// <summary>
    /// Until the user picks an output, a virtual cable is the right guess:
    /// nobody installs one for any other reason, and the default endpoint
    /// would play the clip out loud instead of into the voice app.
    /// </summary>
    private static SoundboardDeviceSettings WithCableDefault(
        SoundboardDeviceSettings settings)
    {
        if (!settings.OutputChosen
            && settings.OutputDeviceId.Length == 0)
        {
            settings.OutputDeviceId =
                AudioEndpointCatalog.PreferredVirtualCablePlaybackId();
        }
        return settings;
    }
}
