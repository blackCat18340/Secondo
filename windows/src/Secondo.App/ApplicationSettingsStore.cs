namespace Secondo.App;

internal sealed class ApplicationSettingsStore
{
    private const int CurrentFormatVersion = 1;
    private static readonly string StorePath =
        JsonStore.PathFor("application-settings.json");

    internal ApplicationPreferences Load()
    {
        ApplicationSettingsData? data =
            JsonStore.Read<ApplicationSettingsData>(StorePath);
        if (data == null || data.FormatVersion != CurrentFormatVersion)
        {
            if (data != null)
            {
                JsonStore.Reject(StorePath, $"format version {data.FormatVersion}");
            }
            return new ApplicationPreferences();
        }

        return new ApplicationPreferences
        {
            RunInBackground = data.RunInBackground,
            AutoDetectDevices = data.AutoDetectDevices,
            Language = LocalizationManager.Normalize(data.Language),
        };
    }

    internal void Save(ApplicationPreferences preferences)
    {
        JsonStore.Write(
            StorePath,
            new ApplicationSettingsData
            {
                FormatVersion = CurrentFormatVersion,
                RunInBackground = preferences.RunInBackground,
                AutoDetectDevices = preferences.AutoDetectDevices,
                Language =
                    LocalizationManager.Normalize(preferences.Language),
            });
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
