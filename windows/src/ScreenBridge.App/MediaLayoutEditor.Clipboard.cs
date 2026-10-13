using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Controls.Primitives;

namespace ScreenBridge.App;

public partial class MediaLayoutEditor
{
    private const string WidgetClipboardFormat = "ScreenBridge.MediaWidget.v1";
    private const string SelectionClipboardFormat = "ScreenBridge.MediaSelection.v1";
    private const int MaximumClipboardWidgetLength = 32768;
    private const int MaximumClipboardSelectionLength = 262144;
    private static readonly JsonSerializerOptions WidgetClipboardOptions = new()
    {
        MaxDepth = 16, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private bool TryHandleWidgetClipboard(Key key, ModifierKeys modifiers, object? source)
    {
        if (modifiers != ModifierKeys.Control || key is not (Key.C or Key.V)
            || IsWidgetTextInput(source) || IsWidgetTextInput(Keyboard.FocusedElement)) return false;
        try
        {
            if (key == Key.C && SelectedItemCount > 0)
            {
                var selection = new ClipboardSelection
                {
                    Layers = _layers.Where(_selection.Contains).Select(layer => MediaLayerData.From(layer.ToModel())).ToList(),
                    Widgets = SelectedWidgets.Select(MediaWidgetData.From).ToList(),
                };
                var data = new DataObject();
                data.SetData(SelectionClipboardFormat, JsonSerializer.Serialize(selection, WidgetClipboardOptions), false);
                if (selection.Layers.Count == 0 && selection.Widgets.Count == 1)
                    data.SetData(WidgetClipboardFormat, JsonSerializer.Serialize(selection.Widgets[0], WidgetClipboardOptions), false);
                Clipboard.SetDataObject(data, true);
                return true;
            }
            if (key != Key.V) return false;
            IDataObject? contents = Clipboard.GetDataObject();
            if (contents?.GetDataPresent(SelectionClipboardFormat, false) == true)
            {
                return contents.GetData(SelectionClipboardFormat, false) is string selectionPayload
                    && TryDecodeClipboardSelection(selectionPayload, out MediaLayout? selection)
                    && selection != null && AddSelectionCopies(selection.Layers, selection.Widgets);
            }
            if (contents?.GetDataPresent(WidgetClipboardFormat, false) != true
                || contents.GetData(WidgetClipboardFormat, false) is not string payload
                || !TryDecodeClipboardWidget(payload, out MediaWidget? widget)) return false;
            return AddWidgetCopy(widget);
        }
        catch (ExternalException)
        {
            MessageBox.Show(this,
                LocalizationManager.Text("無法存取剪貼簿，請再試一次。", "The clipboard is busy. Please try again."),
                LocalizationManager.Text("複製與貼上", "Copy and paste"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return true;
        }
    }

    private static bool IsWidgetTextInput(object? source)
    {
        for (DependencyObject? element = source as DependencyObject; element != null;)
        {
            if (element is TextBoxBase or PasswordBox or ComboBox or Slider) return true;
            element = element switch
            {
                Visual => VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element),
                FrameworkContentElement content => content.Parent,
                _ => LogicalTreeHelper.GetParent(element),
            };
        }
        return false;
    }

    private static bool TryDecodeClipboardWidget(string payload, out MediaWidget? widget)
    {
        widget = null;
        if (string.IsNullOrEmpty(payload) || payload.Length > MaximumClipboardWidgetLength) return false;
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("kind", out JsonElement kind)
                || kind.ValueKind != JsonValueKind.String) return false;
            MediaWidgetData? data = JsonSerializer.Deserialize<MediaWidgetData>(payload, WidgetClipboardOptions);
            if (data?.Kind is not ("value" or "ring" or "dual-ring" or "arc" or "bar" or "chart" or "text")) return false;
            data.Thresholds = data.Thresholds?.Where(entry => entry != null).Take(8).ToList();
            widget = new MediaLayout { Widgets = [data.ToWidget()] }.Normalized().Widgets.Single();
            return widget.Maximum > widget.Minimum;
        }
        catch (JsonException) { return false; }
    }

    private bool AddWidgetCopy(MediaWidget? widget)
    {
        return widget != null && AddSelectionCopies([], [widget]);
    }

    private bool DuplicateSelection() => AddSelectionCopies(
        _layers.Where(_selection.Contains).Select(layer => layer.ToModel()).ToArray(), SelectedWidgets.ToArray());

    private static bool TryDecodeClipboardSelection(string payload, out MediaLayout? selection)
    {
        selection = null;
        if (string.IsNullOrEmpty(payload) || payload.Length > MaximumClipboardSelectionLength) return false;
        try
        {
            ClipboardSelection? data = JsonSerializer.Deserialize<ClipboardSelection>(payload, WidgetClipboardOptions);
            if (data?.Layers == null || data.Widgets == null
                || data.Layers.Count > MediaLayout.MaximumLayers || data.Widgets.Count > MediaLayout.MaximumWidgets
                || data.Layers.Count + data.Widgets.Count == 0
                || data.Layers.Any(layer => layer == null || string.IsNullOrWhiteSpace(layer.Path))
                || data.Widgets.Any(widget => widget == null || !IsLibraryWidgetKind(widget.Kind))) return false;
            foreach (MediaWidgetData widget in data.Widgets)
                widget.Thresholds = widget.Thresholds?.Where(entry => entry != null).Take(8).ToList();
            selection = new MediaLayout
            {
                Layers = data.Layers.Select(layer => layer.ToLayer()).ToArray(),
                Widgets = data.Widgets.Select(widget => widget.ToWidget()).ToArray(),
            }.Normalized();
            return true;
        }
        catch (JsonException) { return false; }
    }

    private bool AddSelectionCopies(IReadOnlyList<MediaLayer> layers, IReadOnlyList<MediaWidget> widgets)
    {
        if (layers.Count + widgets.Count == 0 || _layers.Count + layers.Count > MediaLayout.MaximumLayers
            || _widgets.Count + widgets.Count > MediaLayout.MaximumWidgets
            || layers.Any(layer => !_assets.ContainsKey(layer.Path))) return false;
        if (!_advanced)
        {
            _advanced = true;
            ApplyMode();
        }
        EditorLayer[] mediaCopies = layers.Select(layer => new EditorLayer(_assets[layer.Path], layer)).ToArray();
        MediaWidget[] widgetCopies = widgets.Select(CloneWidget).ToArray();
        _layers.AddRange(mediaCopies);
        _widgets.AddRange(widgetCopies);
        ClearSelection();
        _selection.UnionWith(mediaCopies);
        _widgetSelection.UnionWith(widgetCopies.Select(widget => widget.Id));
        RefreshSelectionPrimary();
        Touch();
        Render();
        return true;
    }

    private static MediaWidget CloneWidget(MediaWidget widget) => widget with
        {
            Id = Guid.NewGuid().ToString("N"),
            Thresholds = widget.Thresholds.Select(entry => entry with { }).ToArray(),
            Style = widget.Style with
            {
                InnerThresholds = widget.Style.InnerThresholds.Select(entry => entry with { }).ToArray(),
                CenterThresholds = widget.Style.CenterThresholds.Select(entry => entry with { }).ToArray(),
            },
        };

    private sealed class ClipboardSelection
    {
        public List<MediaLayerData> Layers { get; set; } = [];
        public List<MediaWidgetData> Widgets { get; set; } = [];
    }
}
