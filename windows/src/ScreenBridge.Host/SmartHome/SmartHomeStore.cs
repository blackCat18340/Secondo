using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenBridge.Windows;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// The keys the brands that need one, and nothing else.
/// </summary>
internal sealed class SmartHomeSettings
{
    public XiaomiAccount? XiaomiAccount { get; set; }
    public List<XiaomiCloud.CloudDevice> XiaomiDevices { get; set; } = [];
    [JsonPropertyName("switchBotToken")]
    public string SwitchBotToken { get; set; } = string.Empty;

    [JsonPropertyName("switchBotSecret")]
    public string SwitchBotSecret { get; set; } = string.Empty;

    /// <summary>miIO device id to its 32-character token.</summary>
    /// <remarks>
    /// Keyed by both forms of the id: the decimal the cloud returns and the
    /// eight hex digits the handshake on the network reports.
    /// </remarks>
    [JsonPropertyName("miioTokens")]
    public Dictionary<string, string> MiioTokens { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>miIO device id to the name its owner gave it.</summary>
    [JsonPropertyName("miioNames")]
    public Dictionary<string, string> MiioNames { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>miIO device id to its model, which picks the command dialect.</summary>
    [JsonPropertyName("miioModels")]
    public Dictionary<string, string> MiioModels { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tuya gwId to its localKey.</summary>
    [JsonPropertyName("tuyaKeys")]
    public Dictionary<string, string> TuyaKeys { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// An infrared air conditioner's last "temperature,mode,fan", since the
    /// remote cannot be asked and its one command carries all three.
    /// </summary>
    [JsonPropertyName("infraredAirConditioners")]
    public Dictionary<string, string> InfraredAirConditioners { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Where the keys and the last scan live.
/// </summary>
/// <remarks>
/// The keys are secrets and go to Windows Credential Manager, the same place the
/// Spotify tokens go. The device list is not a secret and goes to a plain file,
/// because a deck key stores only a device id and needs the address it was last
/// seen at to act without waiting for a fresh scan.
/// </remarks>
internal static class SmartHomeStore
{
    private const string TargetName = "ScreenBridge.SmartHome";

    private static SmartHomeSettings? _cached;

    internal static SmartHomeSettings Settings => _cached ??= Load();

    internal static SmartHomeSettings Load()
    {
        byte[]? data = CredentialVault.Read(TargetName);
        if (data == null) return new SmartHomeSettings();
        try
        {
            return JsonSerializer.Deserialize<SmartHomeSettings>(data)
                ?? new SmartHomeSettings();
        }
        catch (JsonException)
        {
            return new SmartHomeSettings();
        }
    }

    internal static void Save(SmartHomeSettings settings)
    {
        CredentialVault.Write(TargetName, JsonSerializer.SerializeToUtf8Bytes(settings));
        _cached = settings;
    }

    internal static void Clear()
    {
        _cached = null;
        CredentialVault.Delete(TargetName);
    }

    // ------------------------------------------------------------ device cache

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "smarthome-devices.json");

    internal static void SaveDevices(IReadOnlyList<SmartHomeDevice> devices)
    {
        try
        {
            string path = CachePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(devices));
        }
        catch (Exception error) when (error is IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            // A cache that cannot be written only costs a scan later.
        }
    }

    internal static List<SmartHomeDevice> LoadDevices()
    {
        try
        {
            string path = CachePath;
            if (!File.Exists(path))
            {
                return [];
            }
            return (JsonSerializer.Deserialize<List<SmartHomeDevice>>(
                File.ReadAllBytes(path)) ?? [])
                .Select(MiotSpec.RestoreCachedColorMetadata).ToList();
        }
        catch (Exception error) when (error is IOException or JsonException
            or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
