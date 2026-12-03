using System.Windows.Automation;
using System.Windows.Interop;

namespace Secondo.App;

public partial class MediaLayoutEditor
{
    private Panel? _widgetFieldPanel;
    private bool _stripFields;
    // Colour groups nest their own expanders inside a section; those remember
    // being open across a rebuild.
    private readonly Dictionary<string, bool> _expandedWidgetSections = new();
    private Panel WidgetFieldPanel => _widgetFieldPanel ?? WidgetStripFields;

    /// <summary>Starts a group of widget fields. The first group lies along
    /// the strip itself the way the deck's key strip carries title, icon and
    /// colour; every later one becomes a link beside it.</summary>
    private void BeginWidgetSection(string chinese, string english, bool onStrip = false)
    {
        var fields = new StackPanel();
        _stripFields = onStrip;
        if (onStrip)
        {
            fields.Orientation = Orientation.Horizontal;
            fields.VerticalAlignment = VerticalAlignment.Center;
            WidgetStripFields.Children.Add(fields);
        }
        else
        {
            var link = new Button
            {
                Content = LocalizationManager.Text(chinese, english),
                Style = (Style)FindResource("MediaSectionLink"),
                Height = 30, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(0, 0, 16, 0),
            };
            link.Click += (_, _) =>
            {
                WidgetSectionBody.Content = fields;
                WidgetSectionPopup.PlacementTarget = link;
                WidgetSectionPopup.IsOpen = true;
            };
            WidgetStripLinks.Children.Add(link);
        }
        _widgetFieldPanel = fields;
    }

    private void PairWidgetFields(Action first, Action second)
    {
        Panel parent = WidgetFieldPanel;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(9) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel();
        var right = new StackPanel();
        Grid.SetColumn(right, 2);
        row.Children.Add(left);
        row.Children.Add(right);
        try
        {
            _widgetFieldPanel = left; first();
            _widgetFieldPanel = right; second();
        }
        finally
        {
            _widgetFieldPanel = parent;
        }
        parent.Children.Add(row);
    }

    private void AddWidgetField(string chinese, string english, FrameworkElement control)
    {
        string label = LocalizationManager.Text(chinese, english);
        AutomationProperties.SetName(control, label);
        control.Tag = english;
        // On the strip the label sits beside its control and the whole thing
        // stays one line tall, the way the deck's key strip reads.
        var field = new StackPanel
        {
            Orientation = _stripFields ? Orientation.Horizontal : Orientation.Vertical,
            VerticalAlignment = _stripFields ? VerticalAlignment.Center : VerticalAlignment.Stretch,
            Margin = _stripFields ? new Thickness(0, 0, 14, 0) : new Thickness(0, 0, 0, 11),
        };
        field.Children.Add(new TextBlock
        {
            Text = label, Foreground = (Brush)FindResource("MutedTextBrush"), FontSize = 11,
            VerticalAlignment = _stripFields ? VerticalAlignment.Center : VerticalAlignment.Stretch,
            Margin = _stripFields ? new Thickness(0, 0, 8, 0) : new Thickness(0, 0, 0, 5),
            TextWrapping = _stripFields ? TextWrapping.NoWrap : TextWrapping.Wrap,
        });
        if (_stripFields) control.Width = 130;
        field.Children.Add(control);
        WidgetFieldPanel.Children.Add(field);
    }

    private void WidgetLabel(string chinese, string english, bool heading = false)
    {
        WidgetFieldPanel.Children.Add(new TextBlock
        {
            Text = LocalizationManager.Text(chinese, english),
            Foreground = (Brush)FindResource(heading ? "TextBrush" : "MutedTextBrush"),
            FontSize = heading ? 12 : 11,
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, heading ? 10 : 0, 0, 7),
        });
    }

    private void AddWidgetReadOnly(string chinese, string english, string value)
    {
        AddWidgetField(chinese, english, new TextBox
        {
            Text = value, IsReadOnly = true, IsTabStop = false,
            MinHeight = 38, Padding = new Thickness(8, 6, 8, 6), FontSize = 13,
            Background = (Brush)FindResource("EditorWellBrush"),
            BorderBrush = (Brush)FindResource("EditorRuleBrush"),
        });
    }

    private void AddWidgetChoice(string chinese, string english,
        MonitorChoice[] choices, string key, Action<MonitorChoice> changed)
    {
        var combo = new ComboBox
        {
            ItemsSource = choices, Style = (Style)FindResource("InspectorChoice"),
            SelectedItem = choices.FirstOrDefault(choice => choice.Key == key),
            MinHeight = 38, FontSize = 13, Padding = new Thickness(8, 6, 8, 6),
            Background = (Brush)FindResource("EditorWellBrush"),
            BorderBrush = (Brush)FindResource("EditorRuleBrush"),
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is MonitorChoice choice) changed(choice);
        };
        AddWidgetField(chinese, english, combo);
    }

    private sealed record FontChoice(string Key, string Label, string Group, FontFamily Face)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// Every font, each named in its own face and grouped by kind, with the
    /// import button beside it. Only the rows on screen are drawn, so the
    /// large Chinese fonts load when they are scrolled to, not all at once.
    /// </summary>
    private void AddWidgetFontChoice(string key)
    {
        string basic = LocalizationManager.Text("基本", "Basic");
        var choices = new List<FontChoice>
        {
            new("system", LocalizationManager.Text("系統字體", "System"), basic, new FontFamily("Segoe UI")),
            new("sans", LocalizationManager.Text("無襯線", "Sans serif"), basic, new FontFamily("Segoe UI")),
            new("mono", LocalizationManager.Text("等寬", "Monospace"), basic, new FontFamily("Cascadia Mono, Consolas")),
            new("serif", LocalizationManager.Text("襯線", "Serif"), basic, new FontFamily("Georgia")),
        };
        choices.AddRange(MediaFonts.All.Select(font => new FontChoice(font.Key, font.Name,
            MediaFonts.Categories.GetValueOrDefault(font.Category, font.Category), font.Face)));
        var view = new System.Windows.Data.ListCollectionView(choices);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(FontChoice.Group)));

        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(FontChoice.Label)));
        label.SetBinding(TextBlock.FontFamilyProperty, new System.Windows.Data.Binding(nameof(FontChoice.Face)));
        label.SetValue(TextBlock.FontSizeProperty, 15.0);
        label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var header = new FrameworkElementFactory(typeof(TextBlock));
        header.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        header.SetValue(TextBlock.FontSizeProperty, 11.0);
        header.SetValue(TextBlock.MarginProperty, new Thickness(8, 10, 8, 4));
        header.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");

        var combo = new ComboBox
        {
            ItemsSource = view, Style = (Style)FindResource("InspectorChoice"),
            ItemTemplate = new DataTemplate { VisualTree = label },
            SelectedItem = choices.FirstOrDefault(choice => choice.Key == key) ?? choices[0],
            MinHeight = 38, Padding = new Thickness(8, 6, 8, 6), MaxDropDownHeight = 420,
            Background = (Brush)FindResource("EditorWellBrush"),
            BorderBrush = (Brush)FindResource("EditorRuleBrush"),
        };
        combo.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = header } });
        VirtualizingPanel.SetIsVirtualizing(combo, true);
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(combo, true);
        combo.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is FontChoice choice && choice.Key != SelectedWidget?.Style.FontFamily)
                ChangeWidgetStyle(entry => entry with { FontFamily = choice.Key });
        };

        var import = new Button
        {
            Width = 38, Height = 38, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(0),
            Style = (Style)FindResource("IconButton"),
            Content = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 14, Text = "\uE8E5" },
            ToolTip = LocalizationManager.Text("匯入字型…", "Import font…"),
        };
        AutomationProperties.SetName(import, (string)import.ToolTip);
        import.Click += (_, _) => ImportWidgetFont();
        DockPanel.SetDock(import, Dock.Right);
        var row = new DockPanel { LastChildFill = true };
        row.Children.Add(import);
        row.Children.Add(combo);
        AddWidgetField("字體", "Font", row);
    }

    private void ImportWidgetFont()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = LocalizationManager.Text("匯入字型", "Import font"),
            Filter = LocalizationManager.Text("字型檔", "Font files") + " (*.ttf;*.otf)|*.ttf;*.otf",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            string key = MediaFonts.Import(dialog.FileName);
            ChangeWidgetStyle(entry => entry with { FontFamily = key }, rebuild: true);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, error.Message, LocalizationManager.Text("匯入字型", "Import font"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AddWidgetText(string chinese, string english,
        string value, Action<string> changed, bool multiline = false)
    {
        var text = new TextBox
        {
            Text = value, Padding = new Thickness(8, 6, 8, 6), FontSize = 13,
            Foreground = (Brush)FindResource("TextBrush"),
            Background = (Brush)FindResource("EditorWellBrush"),
            BorderBrush = (Brush)FindResource("EditorRuleBrush"),
            MaxLength = multiline ? 300 : 80, AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 70 : 38,
        };
        string? widgetId = _selectedWidgetId;
        text.LostKeyboardFocus += (_, _) =>
        {
            if (_selectedWidgetId == widgetId) changed(text.Text.Trim());
        };
        AddWidgetField(chinese, english, text);
    }

    private void AddWidgetCheck(string chinese, string english,
        bool value, Action<bool> changed)
    {
        var check = new CheckBox
        {
            Content = LocalizationManager.Text(chinese, english), IsChecked = value,
            Style = (Style)FindResource("InspectorToggle"), Margin = new Thickness(0, 0, 0, 11),
        };
        check.Click += (_, _) => changed(check.IsChecked == true);
        WidgetFieldPanel.Children.Add(check);
    }

    private void AddWidgetSlider(string chinese, string english,
        double value, double minimum, double maximum, Action<double> changed)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        var output = new TextBlock
        {
            Foreground = (Brush)FindResource("TextBrush"), FontSize = 11.5,
            TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("Cascadia Mono"),
        };
        bool percent = english.Contains("size", StringComparison.OrdinalIgnoreCase)
            || english.Contains("thickness", StringComparison.OrdinalIgnoreCase);
        string Display(double number) => percent
            ? (number * 100).ToString("0.#", CultureInfo.CurrentCulture) + "%"
            : number.ToString("0.#", CultureInfo.CurrentCulture);
        output.Text = Display(value);
        var slider = new Slider
        {
            Minimum = minimum, Maximum = maximum, Value = value,
            Style = (Style)FindResource("InspectorSlider"), Margin = new Thickness(0, 0, 8, 0),
            SmallChange = (maximum - minimum) / 100,
            LargeChange = (maximum - minimum) / 10,
        };
        AutomationProperties.SetName(slider, LocalizationManager.Text(chinese, english));
        slider.ValueChanged += (_, _) => { output.Text = Display(slider.Value); changed(slider.Value); };
        Grid.SetColumn(output, 1);
        row.Children.Add(slider); row.Children.Add(output);
        AddWidgetField(chinese, english, row);
    }

    private void AddWidgetColor(string chinese, string english, string color, Action<string> changed)
    {
        AddWidgetField(chinese, english, CreateColorField(color, changed));
    }

    private Grid CreateColorField(string color, Action<string> changed)
    {
        string current = color;
        string? widgetId = _selectedWidgetId;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        // An unset colour ("" -- a track left to the faint default, a centre
        // value that follows the text) has nothing to parse: an empty swatch.
        static Brush Swatch(string value) => value.Length == 7 && value[0] == '#' && value[1..].All(Uri.IsHexDigit)
            ? (Brush)new BrushConverter().ConvertFromString(value)! : Brushes.Transparent;
        var swatch = new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(3),
            Background = Swatch(current),
            BorderBrush = (Brush)FindResource("EditorRuleBrush"), BorderThickness = new Thickness(1),
        };
        var choose = new Button
        {
            Content = swatch, Style = (Style)FindResource("InspectorAction"), Padding = new Thickness(4),
            ToolTip = LocalizationManager.Text("選擇顏色", "Choose color"), MinHeight = 38,
        };
        var hex = new TextBox
        {
            Text = current.ToUpperInvariant(), MaxLength = 7, FontSize = 11.5,
            FontFamily = new FontFamily("Cascadia Mono"), Padding = new Thickness(7, 6, 7, 6), MinHeight = 38,
            Margin = new Thickness(6, 0, 6, 0),
            Background = (Brush)FindResource("EditorWellBrush"),
            BorderBrush = (Brush)FindResource("EditorRuleBrush"),
        };
        AutomationProperties.SetName(hex, LocalizationManager.Text("HEX 顏色", "HEX color"));
        void Commit(string selected)
        {
            if (_selectedWidgetId != widgetId) return;
            bool modified = !current.Equals(selected, StringComparison.OrdinalIgnoreCase);
            current = selected;
            hex.Text = selected.ToUpperInvariant();
            swatch.Background = Swatch(selected);
            if (modified) changed(selected);
        }
        hex.LostKeyboardFocus += (_, _) =>
        {
            string selected = hex.Text.Trim().TrimStart('#');
            if (selected.Length == 6 && selected.All(Uri.IsHexDigit))
                Commit("#" + selected.ToLowerInvariant());
            else
                hex.Text = current.ToUpperInvariant();
        };
        choose.Click += (_, _) =>
        {
            using var dialog = new System.Windows.Forms.ColorDialog
            {
                Color = System.Drawing.ColorTranslator.FromHtml(current), FullOpen = true,
            };
            if (dialog.ShowDialog(new PickerDialogOwner(new WindowInteropHelper(this).Handle))
                == System.Windows.Forms.DialogResult.OK)
                Commit($"#{dialog.Color.R:x2}{dialog.Color.G:x2}{dialog.Color.B:x2}");
        };
        var pipette = new Button
        {
            MinHeight = 38, Padding = new Thickness(7), Style = (Style)FindResource("InspectorAction"),
            ToolTip = LocalizationManager.Text("吸管：從螢幕取色", "Eyedropper: pick from the screen"),
            Content = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M8,1 L13,6 M6,3 L11,8 M9,4 L3,10 L2,13 L5,12 L11,6"),
                Width = 14, Height = 14, Stretch = Stretch.Uniform,
                Stroke = (Brush)FindResource("EditorInkBrush"), StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            },
        };
        AutomationProperties.SetName(pipette, LocalizationManager.Text("吸管", "Eyedropper"));
        pipette.Click += (_, _) =>
        {
            try
            {
                if (MediaScreenColorPicker.Pick(this) is string selected) Commit(selected);
            }
            catch (Exception error) when (error is Win32Exception or ExternalException)
            {
                MessageBox.Show(this, LocalizationManager.Text("無法擷取螢幕顏色。", "Unable to sample the screen color."),
                    LocalizationManager.Text("吸管", "Eyedropper"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        Grid.SetColumn(hex, 1); Grid.SetColumn(pipette, 2);
        row.Children.Add(choose); row.Children.Add(hex); row.Children.Add(pipette);
        return row;
    }

    private sealed class PickerDialogOwner(IntPtr handle) : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle => handle;
    }
}
