namespace Secondo.App;

/// <summary>
/// Named layouts the user can reuse across panels.
/// </summary>
/// <remarks>
/// Loading a layout copies it into the panel rather than linking to it, so
/// editing one panel never changes another, and editing a saved layout never
/// changes a panel that is already running. Saving is always explicit.
/// </remarks>
internal sealed class MediaLayoutStore
{
    private const int CurrentFormatVersion = 2;
    /// <summary>Where saved layouts live. The UI render harness points this
    /// at a throwaway file so a screenshot run cannot write into the user's
    /// own layouts, which is exactly what it did once.</summary>
    internal static string? TargetPath { get; set; }

    private static string StorePath => TargetPath ?? JsonStore.PathFor("media-layouts.json");

    private readonly List<SavedMediaLayout> _layouts;
    private readonly string _path;

    internal MediaLayoutStore()
        : this(StorePath)
    {
    }

    /// <summary>Layouts kept in another file: the presets the app ships read this way.</summary>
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

    /// <summary>
    /// Adds a layout, or replaces the one with the same id. Returns the
    /// stored copy, which carries the id the caller should keep.
    /// </summary>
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

    /// <summary>
    /// A name that is not already taken, so "Save as" never silently
    /// produces two entries the user cannot tell apart.
    /// </summary>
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

/// <summary>The picker's "nothing saved" row. The shared header selector
/// reads a name off whatever is selected, so the placeholder carries one
/// rather than being a bare string.</summary>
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
    /// <summary>Shown in the editor's layout picker.</summary>
    public override string ToString()
    {
        return Name;
    }
}
