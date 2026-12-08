
namespace Secondo.App;

internal sealed class VirtualDeckSettingsStore
{
    private const int CurrentFormatVersion = 1;
    private static readonly string StorePath =
        JsonStore.PathFor("virtual-deck-settings.json");

    internal VirtualDeckPreference Load()
    {
        VirtualDeckSettingsData? data =
            JsonStore.Read<VirtualDeckSettingsData>(StorePath);
        if (data == null || data.FormatVersion != CurrentFormatVersion)
        {
            if (data != null)
            {
                JsonStore.Reject(StorePath, $"format version {data.FormatVersion}");
            }
            return new VirtualDeckPreference();
        }
        return new VirtualDeckPreference
        {
            Added = data.Added,
            DeviceSerial = data.DeviceSerial?.Trim() ?? string.Empty,
            Name = NormalizeName(data.Name),
            Layout = NormalizeLayout(data.Layout),
        };
    }

    internal void Save(VirtualDeckPreference preference)
    {
        JsonStore.Write(
            StorePath,
            new VirtualDeckSettingsData
            {
                Added = preference.Added,
                DeviceSerial = preference.DeviceSerial,
                Name = NormalizeName(preference.Name),
                Layout = NormalizeLayout(preference.Layout),
            });
    }

    internal static VirtualDeckLayout CreateDefaultLayout()
    {
        var main = new VirtualDeckPage
        {
            Name = "Main",
            Buttons =
            [
                Button(0, 0, 1, 1, "Play", "play", "media", "playPause"),
                Button(1, 0, 1, 1, "Previous", "previous", "media", "previous"),
                Button(2, 0, 1, 1, "Next", "next", "media", "next"),
                Button(0, 1, 1, 1, "Microphone", "mic", "microphone", "toggle", true),
                Button(1, 1, 1, 1, "Explorer", "folder", "launch", "explorer.exe"),
                Button(2, 1, 1, 1, "Desktop", "desktop", "system", "showDesktop"),
            ],
        };
        var profile = new VirtualDeckProfile
        {
            Name = "Default",
            Pages = [main],
        };
        return new VirtualDeckLayout
        {
            Name = "Virtual Deck",
            Columns = 3,
            Rows = 2,
            Orientation = "landscape",
            DefaultProfileId = profile.Id,
            Profiles = [profile],
            Pages = profile.Pages,
        };
    }

    private static VirtualDeckButton Button(
        int column,
        int row,
        int columnSpan,
        int rowSpan,
        string title,
        string icon,
        string action,
        string value,
        bool toggle = false)
    {
        return new VirtualDeckButton
        {
            Column = column,
            Row = row,
            ColumnSpan = columnSpan,
            RowSpan = rowSpan,
            Title = title,
            ShowTitle = false,
            Icon = icon,
            Color = "#FFFFFF",
            Action = action,
            Value = value,
            Toggle = toggle,
        };
    }

    private static string NormalizeName(string? value)
    {
        string result = value?.Trim() ?? string.Empty;
        if (result.Length == 0)
        {
            return "Virtual Deck";
        }
        return result.Length <= 80 ? result : result[..80];
    }

    private static VirtualDeckLayout NormalizeLayout(VirtualDeckLayout? value)
    {
        if (value == null)
        {
            return CreateDefaultLayout();
        }
        value.Version = VirtualDeckLayout.CurrentVersion;
        value.Name = NormalizeName(value.Name);
        value.Columns = Math.Clamp(
            value.Columns,
            1,
            VirtualDeckLayout.MaximumColumns);
        value.Rows = Math.Clamp(
            value.Rows,
            1,
            VirtualDeckLayout.MaximumRows);
        value.KeyScale = Math.Clamp(
            double.IsFinite(value.KeyScale) ? value.KeyScale : 1,
            VirtualDeckStyle.MinimumKeyScale,
            1);
        value.PanelOpacity = Math.Clamp(
            double.IsFinite(value.PanelOpacity) ? value.PanelOpacity : 0.92,
            0.3,
            1);
        value.FrameColor = NormalizeColor(value.FrameColor, "#191919");
        value.Orientation = string.Equals(
            value.Orientation,
            "portrait",
            StringComparison.OrdinalIgnoreCase)
                ? "portrait"
                : "landscape";
        value.Pages ??= [];
        value.Profiles ??= [];
        value.Assets ??= [];
        if (value.Profiles.Count == 0 && value.Pages.Count > 0)
        {
            value.Profiles.Add(new VirtualDeckProfile
            {
                Name = "Default",
                Pages = value.Pages,
            });
        }
        if (value.Profiles.Count == 0)
        {
            return CreateDefaultLayout();
        }
        foreach (VirtualDeckProfile profile in value.Profiles)
        {
            profile.Id = string.IsNullOrWhiteSpace(profile.Id)
                ? Guid.NewGuid().ToString("N")
                : profile.Id.Trim();
            profile.Name = string.IsNullOrWhiteSpace(profile.Name)
                ? "Profile"
                : profile.Name.Trim();
            profile.Application = profile.Application?.Trim() ?? string.Empty;
            profile.Pages ??= [];
            if (profile.Pages.Count == 0)
            {
                profile.Pages.Add(new VirtualDeckPage { Name = "Main" });
            }
            NormalizePages(profile.Pages, value.Columns, value.Rows);
        }
        if (!value.Profiles.Any(profile => profile.Id.Equals(
                value.DefaultProfileId,
                StringComparison.OrdinalIgnoreCase)))
        {
            value.DefaultProfileId = value.Profiles[0].Id;
        }
        value.Pages = value.Profiles.First(profile => profile.Id.Equals(
            value.DefaultProfileId,
            StringComparison.OrdinalIgnoreCase)).Pages;
        Secondo.Host.SmartHome.SmartHomeDeckControls.Normalize(value);
        AdoptGraphicsCardIcon(value);
        AdoptNewDefaults(value);
        return value;
    }

    internal const string SmartHomeInk = "#FF70D4E2";

    private const string FormerSmartHomeInk = "#FF1F4E63";

    private static void AdoptNewDefaults(VirtualDeckLayout value)
    {
        foreach (VirtualDeckButton button in value.Profiles
            .SelectMany(profile => profile.Pages)
            .Concat(value.Pages)
            .Distinct()
            .SelectMany(page => page.Buttons))
        {
            foreach (VirtualDeckAction monitor in button.Actions.Where(item =>
                item.Type.Equals("monitor", StringComparison.OrdinalIgnoreCase)
                && VirtualDeckMonitorIdentity.IsBatteryCharge(item.Value)))
            {
                if (button.Value == monitor.Value) button.Value = "battery.level";
                monitor.Value = "battery.level";
            }
            foreach (VirtualDeckAction monitor in button.Actions.Where(item =>
                item.Type.Equals("monitor", StringComparison.OrdinalIgnoreCase)
                && item.GetSetting("baseColor").Equals("#34D6C4", StringComparison.OrdinalIgnoreCase)))
            {
                monitor.Settings.Remove("baseColor");
            }
            VirtualDeckAction? action = button.Actions.FirstOrDefault();
            string kind = action == null ? "" : action.Type.ToLowerInvariant() + "." + action.GetSetting("operation", action.Value).ToLowerInvariant();
            button.Icon = (button.Icon.ToLowerInvariant(), kind) switch
            {
                ("smarthome", _) => "lightbulb",
                ("display", "system.extend") => "displayextend",
                ("display", "system.duplicate") => "displayduplicate",
                ("desktop", "system.internal") => "displayinternal",
                ("desktop", "obs.studiomode") => "studiomode",
                _ => button.Icon,
            };
            if (kind.StartsWith("smarthome.", StringComparison.Ordinal)
                && (button.Color.Equals(FormerSmartHomeInk, StringComparison.OrdinalIgnoreCase)
                    || button.Color.Equals("#" + FormerSmartHomeInk[3..], StringComparison.OrdinalIgnoreCase)))
                button.Color = SmartHomeInk;
        }
    }

    private static void AdoptGraphicsCardIcon(VirtualDeckLayout value)
    {
        foreach (VirtualDeckButton button in value.Profiles
            .SelectMany(profile => profile.Pages)
            .Concat(value.Pages)
            .Distinct()
            .SelectMany(page => page.Buttons))
        {
            if (!button.Icon.Equals("monitor", StringComparison.OrdinalIgnoreCase)) continue;
            if (!button.Actions.Any(action =>
                action.Type.Equals("monitor", StringComparison.OrdinalIgnoreCase)
                && action.Value.StartsWith("gpu.", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            button.Icon = "gpu";
        }
    }

    private static string NormalizeColor(string? value, string fallback)
    {
        string result = value?.Trim() ?? string.Empty;
        if (result.Length == 7
            && result[0] == '#'
            && int.TryParse(
                result[1..],
                System.Globalization.NumberStyles.HexNumber,
                null,
                out _))
        {
            return result.ToUpperInvariant();
        }
        return fallback;
    }

    private static void NormalizePages(
        IEnumerable<VirtualDeckPage> pages,
        int columns,
        int rows)
    {
        foreach (VirtualDeckPage page in pages)
        {
            page.Id = string.IsNullOrWhiteSpace(page.Id)
                ? Guid.NewGuid().ToString("N")
                : page.Id.Trim();
            page.Name = string.IsNullOrWhiteSpace(page.Name)
                ? "Page"
                : page.Name.Trim();
            page.Buttons ??= [];
            foreach (VirtualDeckButton button in page.Buttons)
            {
                button.Id = string.IsNullOrWhiteSpace(button.Id)
                    ? Guid.NewGuid().ToString("N")
                    : button.Id.Trim();
                button.Actions ??= [];
                foreach (VirtualDeckAction action in button.Actions.Where(action =>
                    action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase)))
                {
                    if (button.Control == VirtualDeckButton.DialControl
                        && action.Settings.TryGetValue("operation", out string? operation) && operation == "fader")
                        button.Control = VirtualDeckButton.FaderControl;
                    if (VirtualDeckColor.Mode(button) == "rgb") button.Control = VirtualDeckButton.ColorControl;
                }
                button.ExecutionMode = button.ExecutionMode?.Trim().ToLowerInvariant()
                    is VirtualDeckButton.RandomMode
                        or VirtualDeckButton.SwitchMode
                            ? button.ExecutionMode.Trim().ToLowerInvariant()
                            : VirtualDeckButton.SequenceMode;
                button.ColumnSpan = Math.Clamp(button.ColumnSpan, 1, columns);
                button.RowSpan = Math.Clamp(button.RowSpan, 1, rows);
                button.Column = Math.Clamp(
                    button.Column,
                    0,
                    columns - button.ColumnSpan);
                button.Row = Math.Clamp(
                    button.Row,
                    0,
                    rows - button.RowSpan);
            }
        }
    }

    private sealed class VirtualDeckSettingsData
    {
        public int FormatVersion { get; set; } = CurrentFormatVersion;
        public bool Added { get; set; }
        public string DeviceSerial { get; set; } = string.Empty;
        public string Name { get; set; } = "Virtual Deck";
        public VirtualDeckLayout? Layout { get; set; }
    }
}

internal sealed record VirtualDeckPreference
{
    internal bool Added { get; init; }
    internal string DeviceSerial { get; init; } = string.Empty;
    internal string Name { get; init; } = "Virtual Deck";
    internal VirtualDeckLayout Layout { get; init; } =
        VirtualDeckSettingsStore.CreateDefaultLayout();
}
