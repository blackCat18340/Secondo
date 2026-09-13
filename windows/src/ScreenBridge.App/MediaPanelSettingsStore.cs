using System.Text.Json;

namespace ScreenBridge.App;

internal sealed class MediaPanelSettingsStore
{
    private const int CurrentFormatVersion = 3;
    private static readonly string StorePath =
        JsonStore.PathFor("media-panel-settings.json");

    internal IReadOnlyList<MediaPanelPreference> LoadAll()
    {
        string? json = JsonStore.ReadText(StorePath);
        if (json == null)
        {
            return Array.Empty<MediaPanelPreference>();
        }
        try
        {
            // The format version picks the shape, so this store parses the
            // document itself instead of deserializing straight to a type.
            using JsonDocument document = JsonDocument.Parse(json);
            int formatVersion = document.RootElement.TryGetProperty(
                    "FormatVersion",
                    out JsonElement formatElement)
                ? formatElement.GetInt32()
                : 1;
            if (formatVersion == CurrentFormatVersion)
            {
                MediaPanelCollectionData? data = JsonSerializer.Deserialize<
                    MediaPanelCollectionData>(json);
                return NormalizeData(data?.Panels);
            }
            if (formatVersion is 1 or 2)
            {
                IReadOnlyList<MediaPanelPreference> migrated =
                    MigrateSingleMediaPanels(json, formatVersion);
                if (migrated.Count > 0)
                {
                    SaveAll(migrated);
                }
                return migrated;
            }
        }
        catch (JsonException)
        {
        }
        return Array.Empty<MediaPanelPreference>();
    }

    /// <summary>
    /// Before layers existed a panel was one file with a fit mode. That is
    /// exactly a single layer covering the canvas, so every old panel keeps
    /// showing the same thing after the upgrade.
    /// </summary>
    private static IReadOnlyList<MediaPanelPreference>
        MigrateSingleMediaPanels(string json, int formatVersion)
    {
        var legacy = JsonSerializer.Deserialize<LegacyCollectionData>(json);
        IEnumerable<LegacyPanelData> panels = formatVersion == 2
            ? legacy?.Panels ?? []
            : legacy?.Added == true ? [legacy.AsSinglePanel()] : [];
        return panels
            .Select(panel => NormalizePreference(new MediaPanelPreference
            {
                Id = panel.Id,
                Name = panel.Name,
                DeviceSerial = panel.DeviceSerial,
                Width = panel.Width,
                Height = panel.Height,
                AutoStart = panel.AutoStart,
                Layout = new MediaLayout
                {
                    Orientation = panel.Orientation,
                    Layers = string.IsNullOrWhiteSpace(panel.MediaPath)
                        ? []
                        : [
                            // Old panels carried their own fit mode and
                            // focal offsets; a covering layer reads exactly
                            // those, so nothing changes on screen.
                            new MediaLayer
                            {
                                Path = panel.MediaPath,
                                Cover = true,
                                Fit = panel.Fit,
                                CenterX = panel.OffsetX,
                                CenterY = panel.OffsetY,
                            },
                        ],
                },
            }))
            .ToArray();
    }

    internal void SaveAll(
        IReadOnlyCollection<MediaPanelPreference> preferences)
    {
        JsonStore.Write(
            StorePath,
            new MediaPanelCollectionData
            {
                Panels = preferences
                    .Select(NormalizePreference)
                    .Select(ToData)
                    .ToList(),
            });
    }

    private static MediaPanelSettingsData ToData(
        MediaPanelPreference preference)
    {
        return new MediaPanelSettingsData
        {
            Id = preference.Id,
            Name = preference.Name,
            DeviceSerial = preference.DeviceSerial,
            Width = preference.Width,
            Height = preference.Height,
            AutoStart = preference.AutoStart,
            Orientation = preference.Layout.Orientation,
            LayoutId = preference.Layout.LayoutId,
            Layers = preference.Layout.Layers
                .Select(MediaLayerData.From)
                .ToList(),
        };
    }

    private static IReadOnlyList<MediaPanelPreference> NormalizeData(
        IEnumerable<MediaPanelSettingsData>? values)
    {
        if (values == null)
        {
            return Array.Empty<MediaPanelPreference>();
        }
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<MediaPanelPreference>();
        foreach (MediaPanelSettingsData value in values)
        {
            MediaPanelPreference preference = NormalizePreference(new()
            {
                Id = value.Id,
                Name = value.Name,
                DeviceSerial = value.DeviceSerial,
                Width = value.Width,
                Height = value.Height,
                AutoStart = value.AutoStart,
                Layout = new MediaLayout
                {
                    Orientation = value.Orientation,
                    LayoutId = value.LayoutId,
                    Layers = (value.Layers ?? [])
                        .Select(layer => layer.ToLayer())
                        .ToArray(),
                },
            });
            while (!ids.Add(preference.Id))
            {
                preference = preference with
                {
                    Id = Guid.NewGuid().ToString("N"),
                };
            }
            result.Add(preference);
        }
        return result;
    }

    private static MediaPanelPreference NormalizePreference(
        MediaPanelPreference preference)
    {
        return preference with
        {
            Id = NormalizeId(preference.Id),
            Name = NormalizeName(preference.Name),
            DeviceSerial = preference.DeviceSerial?.Trim() ?? string.Empty,
            Width = Math.Clamp(preference.Width, 64, 8192),
            Height = Math.Clamp(preference.Height, 64, 8192),
            Layout = preference.Layout.Normalized(),
        };
    }

    private static string NormalizeId(string? value)
    {
        return Guid.TryParse(value, out Guid id)
            ? id.ToString("N")
            : Guid.NewGuid().ToString("N");
    }

    private static string NormalizeName(string? value)
    {
        string name = value?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return "Media Panel";
        }
        return name.Length <= 80 ? name : name[..80];
    }

    private sealed class MediaPanelCollectionData
    {
        public int FormatVersion { get; set; } = CurrentFormatVersion;
        public List<MediaPanelSettingsData> Panels { get; set; } = [];
    }

    private sealed class MediaPanelSettingsData
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = "Media Panel";
        public string DeviceSerial { get; set; } = string.Empty;
        public int Width { get; set; } = 480;
        public int Height { get; set; } = 480;
        public string Orientation { get; set; } = "portrait";
        public string LayoutId { get; set; } = string.Empty;
        public List<MediaLayerData>? Layers { get; set; }
        public bool AutoStart { get; set; } = true;
    }

    private sealed class LegacyCollectionData : LegacyPanelData
    {
        public List<LegacyPanelData>? Panels { get; set; }
        public bool Added { get; set; }

        internal LegacyPanelData AsSinglePanel()
        {
            return new LegacyPanelData
            {
                Id = Id,
                Name = Name,
                DeviceSerial = DeviceSerial,
                MediaPath = MediaPath,
                Width = Width,
                Height = Height,
                Orientation = Orientation,
                AutoStart = AutoStart,
            };
        }
    }

    private class LegacyPanelData
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = "Media Panel";
        public string DeviceSerial { get; set; } = string.Empty;
        public string MediaPath { get; set; } = string.Empty;
        public int Width { get; set; } = 480;
        public int Height { get; set; } = 480;
        public string Orientation { get; set; } = "portrait";
        public string Fit { get; set; } = "crop";
        public double OffsetX { get; set; } = 0.5;
        public double OffsetY { get; set; } = 0.5;
        public bool AutoStart { get; set; } = true;
    }
}

internal sealed class MediaLayerData
{
    public string Path { get; set; } = string.Empty;
    public double CenterX { get; set; } = 0.5;
    public double CenterY { get; set; } = 0.5;
    public double Width { get; set; } = 0.5;
    public bool Cover { get; set; }
    public string Fit { get; set; } = "fit";
    public double Opacity { get; set; } = 1;
    public double Rotation { get; set; }

    internal static MediaLayerData From(MediaLayer layer)
    {
        return new MediaLayerData
        {
            Path = layer.Path,
            CenterX = layer.CenterX,
            CenterY = layer.CenterY,
            Width = layer.Width,
            Cover = layer.Cover,
            Fit = layer.Fit,
            Opacity = layer.Opacity,
            Rotation = layer.Rotation,
        };
    }

    internal MediaLayer ToLayer()
    {
        return new MediaLayer
        {
            Path = Path,
            CenterX = CenterX,
            CenterY = CenterY,
            Width = Width,
            Cover = Cover,
            Fit = Fit,
            Opacity = Opacity,
            Rotation = Rotation,
        };
    }
}

internal sealed record MediaPanelPreference
{
    internal string Id { get; init; } = Guid.NewGuid().ToString("N");
    internal string Name { get; init; } = "Media Panel";
    internal string DeviceSerial { get; init; } = string.Empty;
    internal int Width { get; init; } = 480;
    internal int Height { get; init; } = 480;
    internal MediaLayout Layout { get; init; } = new();
    internal bool AutoStart { get; init; } = true;
}
