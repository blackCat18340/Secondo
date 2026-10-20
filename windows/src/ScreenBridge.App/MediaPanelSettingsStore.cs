using System.Text.Json;

namespace ScreenBridge.App;

internal sealed class MediaPanelSettingsStore
{
    private const int CurrentFormatVersion = 4;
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
            if (formatVersion is 3 or CurrentFormatVersion)
            {
                MediaPanelCollectionData? data = JsonSerializer.Deserialize<
                    MediaPanelCollectionData>(json);
                IReadOnlyList<MediaPanelPreference> result =
                    NormalizeData(data?.Panels);
                if (formatVersion != CurrentFormatVersion)
                {
                    SaveAll(result);
                }
                return result;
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
            BackgroundColor = preference.Layout.BackgroundColor,
            LayoutId = preference.Layout.LayoutId,
            Layers = preference.Layout.Layers
                .Select(MediaLayerData.From)
                .ToList(),
            Widgets = preference.Layout.Widgets
                .Select(MediaWidgetData.From)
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
                    BackgroundColor = value.BackgroundColor,
                    LayoutId = value.LayoutId,
                    Layers = (value.Layers ?? [])
                        .Select(layer => layer.ToLayer())
                        .ToArray(),
                    Widgets = (value.Widgets ?? [])
                        .Select(widget => widget.ToWidget())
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
        public string BackgroundColor { get; set; } = "#000000";
        public List<MediaLayerData>? Layers { get; set; }
        public List<MediaWidgetData>? Widgets { get; set; }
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

internal sealed class MediaWidgetData
{
    public MediaWidgetStyle? Style { get; set; }
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = "value";
    public string Metric { get; set; } = "cpu.usage";
    public string SecondaryMetric { get; set; } = string.Empty;
    public string Title { get; set; } = "CPU";
    public string SecondaryTitle { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public double CenterX { get; set; } = 0.5;
    public double CenterY { get; set; } = 0.5;
    public double Width { get; set; } = 0.35;
    public double Height { get; set; } = 0.22;
    public double Minimum { get; set; }
    public double Maximum { get; set; } = 100;
    public double StrokeWidth { get; set; } = 0.09;
    public double InnerStrokeWidth { get; set; } = 0.07;
    public bool ShowTitle { get; set; } = true;
    public bool ShowLegend { get; set; } = true;
    public bool ShowBorder { get; set; }
    public string Color { get; set; } = "#34d6c4";
    public string SecondaryColor { get; set; } = "#9bc4d5";
    public string TrackColor { get; set; } = "#334147";
    public string TextColor { get; set; } = "#f1f5f6";
    public List<MediaWidgetThresholdData>? Thresholds { get; set; }

    internal static MediaWidgetData From(MediaWidget widget)
    {
        return new MediaWidgetData
        {
            Style = widget.Style,
            Id = widget.Id,
            Kind = widget.Kind,
            Metric = widget.Metric,
            SecondaryMetric = widget.SecondaryMetric,
            Title = widget.Title,
            SecondaryTitle = widget.SecondaryTitle,
            Text = widget.Text,
            CenterX = widget.CenterX,
            CenterY = widget.CenterY,
            Width = widget.Width,
            Height = widget.Height,
            Minimum = widget.Minimum,
            Maximum = widget.Maximum,
            StrokeWidth = widget.StrokeWidth,
            InnerStrokeWidth = widget.InnerStrokeWidth,
            ShowTitle = widget.ShowTitle,
            ShowLegend = widget.ShowLegend,
            ShowBorder = widget.ShowBorder,
            Color = widget.Color,
            SecondaryColor = widget.SecondaryColor,
            TrackColor = widget.TrackColor,
            TextColor = widget.TextColor,
            Thresholds = widget.Thresholds
                .Select(MediaWidgetThresholdData.From)
                .ToList(),
        };
    }

    internal MediaWidget ToWidget()
    {
        return new MediaWidget
        {
            Style = Style ?? new MediaWidgetStyle
            {
                ColorMode = (Thresholds?.Count ?? 0) > 0 ? "threshold" : "fixed",
            },
            Id = Id,
            Kind = Kind,
            Metric = Metric,
            SecondaryMetric = SecondaryMetric,
            Title = Title,
            SecondaryTitle = SecondaryTitle,
            Text = Text,
            CenterX = CenterX,
            CenterY = CenterY,
            Width = Width,
            Height = Height,
            Minimum = Minimum,
            Maximum = Maximum,
            StrokeWidth = StrokeWidth,
            InnerStrokeWidth = InnerStrokeWidth,
            ShowTitle = ShowTitle,
            ShowLegend = ShowLegend,
            ShowBorder = ShowBorder,
            Color = Color,
            SecondaryColor = SecondaryColor,
            TrackColor = TrackColor,
            TextColor = TextColor,
            Thresholds = (Thresholds ?? [])
                .Select(entry => entry.ToThreshold())
                .ToArray(),
        };
    }
}

internal sealed class MediaWidgetThresholdData
{
    public double Value { get; set; }
    public string Color { get; set; } = "#ffcc66";

    internal static MediaWidgetThresholdData From(
        MediaWidgetThreshold threshold)
    {
        return new MediaWidgetThresholdData
        {
            Value = threshold.Value,
            Color = threshold.Color,
        };
    }

    internal MediaWidgetThreshold ToThreshold()
    {
        return new MediaWidgetThreshold
        {
            Value = Value,
            Color = Color,
        };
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
