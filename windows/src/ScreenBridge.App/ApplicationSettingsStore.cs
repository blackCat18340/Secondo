using System.IO;
using System.Text.Json;

namespace ScreenBridge.App;

internal sealed class ApplicationSettingsStore
{
    private const int CurrentFormatVersion = 1;
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "application-settings.json");

    internal ApplicationPreferences Load()
    {
        try
        {
            if (!File.Exists(StorePath))
            {
                return new ApplicationPreferences();
            }

            string json = File.ReadAllText(StorePath);
            ApplicationSettingsData? data =
                JsonSerializer.Deserialize<ApplicationSettingsData>(json);
            if (data == null
                || data.FormatVersion != CurrentFormatVersion)
            {
                return new ApplicationPreferences();
            }

            return new ApplicationPreferences
            {
                RunInBackground = data.RunInBackground,
                AutoDetectDevices = data.AutoDetectDevices,
                Language = LocalizationManager.Normalize(data.Language),
            };
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (JsonException)
        {
        }

        return new ApplicationPreferences();
    }

    internal void Save(ApplicationPreferences preferences)
    {
        string? directory = Path.GetDirectoryName(StorePath);
        if (directory == null)
        {
            throw new InvalidOperationException(
                "The ScreenBridge settings directory is unavailable.");
        }

        Directory.CreateDirectory(directory);
        var data = new ApplicationSettingsData
        {
            FormatVersion = CurrentFormatVersion,
            RunInBackground = preferences.RunInBackground,
            AutoDetectDevices = preferences.AutoDetectDevices,
            Language = LocalizationManager.Normalize(preferences.Language),
        };
        string json = JsonSerializer.Serialize(
            data,
            new JsonSerializerOptions
            {
                WriteIndented = true,
            });
        string temporaryPath = StorePath + ".tmp";
        File.WriteAllText(temporaryPath, json);
        File.Move(temporaryPath, StorePath, overwrite: true);
    }

    private sealed class ApplicationSettingsData
    {
        public int FormatVersion { get; set; } = CurrentFormatVersion;

        public bool RunInBackground { get; set; } = true;

        public bool AutoDetectDevices { get; set; } = true;

        public string Language { get; set; } =
            LocalizationManager.TraditionalChinese;
    }
}

internal sealed class ApplicationPreferences
{
    internal bool RunInBackground { get; init; } = true;

    internal bool AutoDetectDevices { get; init; } = true;

    internal string Language { get; init; } =
        LocalizationManager.TraditionalChinese;
}
