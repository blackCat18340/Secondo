using System.Text.Json;
using System.Text.Json.Serialization;
using Secondo.Windows;

namespace Secondo.Host.SmartHome;

internal sealed class SmartHomeSettings
{
    public XiaomiAccount? XiaomiAccount { get; set; }
    public List<XiaomiCloud.CloudDevice> XiaomiDevices { get; set; } = [];
    [JsonPropertyName("switchBotToken")]
    public string SwitchBotToken { get; set; } = string.Empty;

    [JsonPropertyName("switchBotSecret")]
    public string SwitchBotSecret { get; set; } = string.Empty;

    [JsonPropertyName("miioTokens")]
    public Dictionary<string, string> MiioTokens { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("miioNames")]
    public Dictionary<string, string> MiioNames { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("miioModels")]
    public Dictionary<string, string> MiioModels { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("tuyaKeys")]
    public Dictionary<string, string> TuyaKeys { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("infraredAirConditioners")]
    public Dictionary<string, string> InfraredAirConditioners { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

internal static class SmartHomeStore
{
    private const string TargetName = "Secondo.SmartHome";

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

    private static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Secondo",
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
