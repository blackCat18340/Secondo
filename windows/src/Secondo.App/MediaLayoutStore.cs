namespace Secondo.App;

internal sealed class MediaLayoutStore
{
    private const int CurrentFormatVersion = 2;
    internal static string? TargetPath { get; set; }

    private static string StorePath => TargetPath ?? JsonStore.PathFor("media-layouts.json");

    private readonly List<SavedMediaLayout> _layouts;
    private readonly string _path;

    internal MediaLayoutStore()
        : this(StorePath)
    {
    }

    internal MediaLayoutStore(string path)
    {
        _path = path;
        CollectionData? data = JsonStore.Read<CollectionData>(path);
        _layouts = data?.FormatVersion is 1 or CurrentFormatVersion
            ? (data.Layouts ?? [])
                .Select(entry => entry.ToSaved())
                .Where(layout => layout.Name.Length > 0)
                .ToList()
            : [];
    }

    internal IReadOnlyList<SavedMediaLayout> Layouts => _layouts;

    internal SavedMediaLayout? Find(string id)
    {
        return _layouts.FirstOrDefault(layout => layout.Id.Equals(
            id,
            StringComparison.OrdinalIgnoreCase));
    }

    internal SavedMediaLayout Save(
        string? id,
        string name,
        MediaLayout layout)
    {
        var saved = new SavedMediaLayout(
            string.IsNullOrWhiteSpace(id)
                ? Guid.NewGuid().ToString("N")
                : id,
            NormalizeName(name),
            layout.Normalized());
        int index = _layouts.FindIndex(entry => entry.Id.Equals(
            saved.Id,
            StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            _layouts[index] = saved;
        }
        else
        {
            _layouts.Add(saved);
        }
        Persist();
        return saved;
    }

    internal void Delete(string id)
    {
        if (_layouts.RemoveAll(layout => layout.Id.Equals(
                id,
                StringComparison.OrdinalIgnoreCase)) > 0)
        {
            Persist();
        }
    }

    internal string SuggestName(string preferred)
    {
        string baseName = NormalizeName(preferred);
        if (_layouts.All(layout => !layout.Name.Equals(
                baseName,
                StringComparison.CurrentCultureIgnoreCase)))
        {
            return baseName;
        }
        for (int suffix = 2; suffix < 1000; suffix++)
        {
            string candidate = $"{baseName} {suffix}";
            if (_layouts.All(layout => !layout.Name.Equals(
                    candidate,
                    StringComparison.CurrentCultureIgnoreCase)))
            {
                return candidate;
            }
        }
        return baseName;
    }

    private void Persist()
    {
        JsonStore.Write(
            _path,
            new CollectionData
            {
                Layouts = _layouts
                    .Select(LayoutData.From)
                    .ToList(),
            });
    }

    private static string NormalizeName(string? value)
    {
        string name = value?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return LocalizationManager.Text("未命名版面", "Untitled layout");
        }
        return name.Length <= 60 ? name : name[..60];
    }

    private sealed class CollectionData
    {
        public int FormatVersion { get; set; } = CurrentFormatVersion;
        public List<LayoutData>? Layouts { get; set; }
    }

    private sealed class LayoutData
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Orientation { get; set; } = "portrait";
        public double DesignAspect { get; set; }
        public string BackgroundColor { get; set; } = "#000000";
        public List<MediaLayerData>? Layers { get; set; }
        public List<MediaWidgetData>? Widgets { get; set; }

        internal static LayoutData From(SavedMediaLayout saved)
        {
            return new LayoutData
            {
                Id = saved.Id,
                Name = saved.Name,
                Orientation = saved.Layout.Orientation,
                DesignAspect = saved.Layout.DesignAspect,
                BackgroundColor = saved.Layout.BackgroundColor,
                Layers = saved.Layout.Layers
                    .Select(MediaLayerData.From)
                    .ToList(),
                Widgets = saved.Layout.Widgets
                    .Select(MediaWidgetData.From)
                    .ToList(),
            };
        }

        internal SavedMediaLayout ToSaved()
        {
            return new SavedMediaLayout(
                Guid.TryParse(Id, out Guid id)
                    ? id.ToString("N")
                    : Guid.NewGuid().ToString("N"),
                Name?.Trim() ?? string.Empty,
                new MediaLayout
                {
                    Orientation = Orientation,
                    DesignAspect = DesignAspect,
                    BackgroundColor = BackgroundColor,
                    Layers = (Layers ?? [])
                        .Select(layer => layer.ToLayer())
                        .ToArray(),
                    Widgets = (Widgets ?? [])
                        .Select(widget => widget.ToWidget())
                        .ToArray(),
                }.Normalized());
        }
    }
}

internal sealed record UnsavedMediaLayout(string Name)
{
    public override string ToString()
    {
        return Name;
    }
}

internal sealed record SavedMediaLayout(
    string Id,
    string Name,
    MediaLayout Layout)
{
    public override string ToString()
    {
        return Name;
    }
}
