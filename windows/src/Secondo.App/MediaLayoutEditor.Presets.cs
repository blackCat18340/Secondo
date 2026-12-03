using System.Windows.Media.Imaging;

namespace Secondo.App;

/// <summary>
/// The layouts the app ships: read-only starting points, kept apart from the
/// layouts the user saves. presets/media holds them in the saved-layout
/// format, with the pictures they draw on and a thumbnail each.
/// </summary>
internal static class MediaLayoutPresets
{
    internal static string Folder { get; set; } = Path.Combine(AppContext.BaseDirectory, "presets", "media");

    private static IReadOnlyList<SavedMediaLayout>? _all;

    internal static IReadOnlyList<SavedMediaLayout> All =>
        _all ??= new MediaLayoutStore(Path.Combine(Folder, "presets.json")).Layouts;

    /// <summary>The file names each preset "中文|English"; this is the half for the current language.</summary>
    internal static string DisplayName(SavedMediaLayout preset)
    {
        string[] parts = preset.Name.Split('|', 2);
        return parts.Length == 2 ? LocalizationManager.Text(parts[0], parts[1]) : preset.Name;
    }

    internal static string Thumbnail(SavedMediaLayout preset) => Path.Combine(Folder, "thumbs", preset.Id + ".jpg");
}

public partial class MediaLayoutEditor
{
    private const string PresetsTag = "presets";

    private void ShowPresets()
    {
        if (PresetPanel.Children.Count == 0)
        {
            foreach (SavedMediaLayout preset in MediaLayoutPresets.All) PresetPanel.Children.Add(PresetTile(preset));
        }
        PresetOverlay.Visibility = Visibility.Visible;
        ((UIElement?)PresetPanel.Children.OfType<Button>().FirstOrDefault() ?? ClosePresetsButton).Focus();
    }

    private Button PresetTile(SavedMediaLayout preset)
    {
        bool portrait = preset.Layout.IsPortrait;
        var picture = new Image { Stretch = Stretch.UniformToFill };
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(MediaLayoutPresets.Thumbnail(preset));
            image.EndInit();
            image.Freeze();
            picture.Source = image;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or UriFormatException)
        {
        }
        string name = MediaLayoutPresets.DisplayName(preset);
        var label = new TextBlock
        {
            Text = name, Margin = new Thickness(2, 8, 2, 2), TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = (double)FindResource("TextBody"),
        };
        var tile = new Button
        {
            Margin = new Thickness(0, 0, 14, 14),
            Padding = new Thickness(4),
            Style = (Style)FindResource("EditorLibraryRow"),
            Content = new StackPanel
            {
                Children =
                {
                    new Border
                    {
                        Width = portrait ? 120 : 270, Height = portrait ? 267 : 122,
                        CornerRadius = new CornerRadius(8), ClipToBounds = true,
                        Background = (Brush)FindResource("WellBrush"), Child = picture,
                    },
                    label,
                },
            },
        };
        System.Windows.Automation.AutomationProperties.SetName(tile, name);
        tile.Click += (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            ApplyPreset(preset);
        };
        return tile;
    }

    /// <summary>
    /// A preset becomes the canvas, unsaved: keeping it is "Save as new",
    /// which makes it one of the user's own. Its pictures join the media
    /// library, as anything placed on a canvas does; a GIF it names is the
    /// user's own and comes from the library, or is left out.
    /// </summary>
    private void ApplyPreset(SavedMediaLayout preset)
    {
        PresetOverlay.Visibility = Visibility.Collapsed;
        if (!ConfirmReplace(LocalizationManager.Text("套用預設版面", "Use preset layout")))
        {
            return;
        }
        IReadOnlyList<string> library = _store.Enumerate();
        var layers = new List<MediaLayer>();
        foreach (MediaLayer layer in preset.Layout.Layers)
        {
            string bundled = Path.Combine(MediaLayoutPresets.Folder, layer.Path);
            string? path = File.Exists(bundled)
                ? ImportBundled(bundled)
                : library.FirstOrDefault(file => Path.GetFileName(file).Equals(layer.Path, StringComparison.OrdinalIgnoreCase));
            if (path != null) layers.Add(layer with { Path = path });
        }
        ReloadAssets();
        _layoutId = null;
        Apply(preset.Layout with { Layers = layers, LayoutId = string.Empty });
        // Apply picks the top layer, which here is a fade nobody means to edit.
        ClearSelection();
        RefreshLayoutPicker();
        Render();
    }

    private string? ImportBundled(string path)
    {
        try
        {
            return _store.Import(path);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void ClosePresets_Click(object sender, RoutedEventArgs args)
    {
        args.Handled = true;
        PresetOverlay.Visibility = Visibility.Collapsed;
        LayoutPicker.Focus();
    }

    private void PresetBackdrop_MouseDown(object sender, MouseButtonEventArgs args)
    {
        if (ReferenceEquals(args.OriginalSource, PresetOverlay)) ClosePresets_Click(sender, args);
    }
}
