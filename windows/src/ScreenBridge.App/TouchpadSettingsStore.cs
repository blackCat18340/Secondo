using System.IO;
using System.Text.Json;

namespace ScreenBridge.App;

internal sealed class TouchpadSettingsStore
{
    private const int CurrentFormatVersion = 2;
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "touchpad-settings.json");

    internal TouchpadPreference Load()
    {
        try
        {
            if (!File.Exists(StorePath))
            {
                return new TouchpadPreference();
            }

            string json = File.ReadAllText(StorePath);
            TouchpadSettingsData? data =
                JsonSerializer.Deserialize<TouchpadSettingsData>(json);
            if (data == null
                || data.FormatVersion != CurrentFormatVersion)
            {
                return new TouchpadPreference();
            }

            return new TouchpadPreference
            {
                Added = data.Added,
                DeviceSerial = data.DeviceSerial?.Trim() ?? string.Empty,
                PointerSpeed = Math.Clamp(data.PointerSpeed, 0.35, 3.0),
                NaturalScrolling = data.NaturalScrolling,
                TapToClick = data.TapToClick,
                TapDrag = data.TapDrag,
                ThreeFingerDrag = data.ThreeFingerDrag,
                Haptics = data.Haptics,
                MultiFingerGestures = data.MultiFingerGestures,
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

        return new TouchpadPreference();
    }

    internal void Save(TouchpadPreference preference)
    {
        string? directory = Path.GetDirectoryName(StorePath);
        if (directory == null)
        {
            throw new InvalidOperationException(
                "The ScreenBridge settings directory is unavailable.");
        }

        Directory.CreateDirectory(directory);
        var data = new TouchpadSettingsData
        {
            FormatVersion = CurrentFormatVersion,
            Added = preference.Added,
            DeviceSerial = preference.DeviceSerial,
            PointerSpeed = Math.Clamp(
                preference.PointerSpeed,
                0.35,
                3.0),
            NaturalScrolling = preference.NaturalScrolling,
            TapToClick = preference.TapToClick,
            TapDrag = preference.TapDrag,
            ThreeFingerDrag = preference.ThreeFingerDrag,
            Haptics = preference.Haptics,
            MultiFingerGestures = preference.MultiFingerGestures,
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

    private sealed class TouchpadSettingsData
    {
        public int FormatVersion { get; set; } = CurrentFormatVersion;

        public bool Added { get; set; }

        public string DeviceSerial { get; set; } = string.Empty;

        public double PointerSpeed { get; set; } = 1.0;

        public bool NaturalScrolling { get; set; } = true;

        public bool TapToClick { get; set; } = true;

        public bool TapDrag { get; set; } = true;

        public bool ThreeFingerDrag { get; set; }

        public bool Haptics { get; set; } = true;

        public bool MultiFingerGestures { get; set; } = true;
    }
}

internal sealed record TouchpadPreference
{
    internal bool Added { get; init; }

    internal string DeviceSerial { get; init; } = string.Empty;

    internal double PointerSpeed { get; init; } = 1.0;

    internal bool NaturalScrolling { get; init; } = true;

    internal bool TapToClick { get; init; } = true;

    internal bool TapDrag { get; init; } = true;

    internal bool ThreeFingerDrag { get; init; }

    internal bool Haptics { get; init; } = true;

    internal bool MultiFingerGestures { get; init; } = true;
}
