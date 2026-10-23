using System.Windows.Automation;

namespace ScreenBridge.App;

public partial class MediaLayoutEditor
{
    private enum WidgetColorTarget { Outer, Inner, Center }

    private void AddDualRingColorGroup(MediaWidget widget, WidgetColorTarget target,
        string chinese, string english)
    {
        Panel parent = WidgetFieldPanel;
        string key = "Color." + target;
        string source = target switch
        {
            WidgetColorTarget.Inner => widget.SecondaryMetric,
            WidgetColorTarget.Center => string.IsNullOrEmpty(widget.Style.CenterMetric) ? widget.Metric : widget.Style.CenterMetric,
            _ => widget.Metric,
        };
        var fields = new StackPanel();
        var section = new Expander
        {
            Header = LocalizationManager.Text(chinese, english), Content = fields,
            // The header's summary line, not a place to park the key this
            // group remembers itself by: that was being shown to the user.
            Tag = MetricChoices.FirstOrDefault(choice => choice.Key == source)?.Label ?? source,
            Style = (Style)FindResource("InspectorSection"),
            IsExpanded = _expandedWidgetSections.TryGetValue(key, out bool saved) && saved,
        };
        section.Expanded += (_, args) => { if (ReferenceEquals(args.OriginalSource, section)) _expandedWidgetSections[key] = true; };
        section.Collapsed += (_, args) => { if (ReferenceEquals(args.OriginalSource, section)) _expandedWidgetSections[key] = false; };
        parent.Children.Add(section);
        _widgetFieldPanel = fields;
        try
        {
            string mode = target switch
            {
                WidgetColorTarget.Inner => widget.Style.InnerColorMode,
                WidgetColorTarget.Center => widget.Style.CenterColorMode,
                _ => widget.Style.ColorMode,
            };
            AddWidgetChoice("顏色模式", "Color mode",
                [Choice("fixed", "固定色", "Fixed"), Choice("threshold", "依數值變色", "Thresholds")],
                mode, choice => ChangeWidgetStyle(style => target switch
                {
                    WidgetColorTarget.Inner => style with { InnerColorMode = choice.Key },
                    WidgetColorTarget.Center => style with { CenterColorMode = choice.Key },
                    _ => style with { ColorMode = choice.Key },
                }, true));
            string color = target switch
            {
                WidgetColorTarget.Inner => widget.SecondaryColor,
                WidgetColorTarget.Center => string.IsNullOrEmpty(widget.Style.CenterColor) ? widget.TextColor : widget.Style.CenterColor,
                _ => widget.Color,
            };
            AddWidgetColor("基本色", "Base color", color,
                next => ChangeWidget(entry => target switch
                {
                    WidgetColorTarget.Inner => entry with { SecondaryColor = next },
                    WidgetColorTarget.Center => entry with { Style = entry.Style with { CenterColor = next } },
                    _ => entry with { Color = next },
                }));
            if (mode == "threshold") AddThresholdEditor(widget, target);
        }
        finally
        {
            _widgetFieldPanel = parent;
        }
    }

    private static IReadOnlyList<MediaWidgetThreshold> ColorThresholds(MediaWidget widget, WidgetColorTarget target) =>
        target == WidgetColorTarget.Outer ? widget.Thresholds
            : (target == WidgetColorTarget.Inner ? widget.Style.InnerThresholds : widget.Style.CenterThresholds)
                .Select(entry => new MediaWidgetThreshold { Value = entry.Value, Color = entry.Color }).ToArray();

    private static MediaWidget WithColorThresholds(MediaWidget widget, WidgetColorTarget target,
        IEnumerable<MediaWidgetThreshold> thresholds)
    {
        if (target == WidgetColorTarget.Outer) return widget with { Thresholds = thresholds.Take(8).ToArray() };
        MediaColorThreshold[] values = thresholds.Take(8)
            .Select(entry => new MediaColorThreshold { Value = entry.Value, Color = entry.Color }).ToArray();
        return widget with
        {
            Style = target == WidgetColorTarget.Inner
                ? widget.Style with { InnerThresholds = values } : widget.Style with { CenterThresholds = values },
        };
    }

    private void AddThresholdEditor(MediaWidget widget, WidgetColorTarget target)
    {
        IReadOnlyList<MediaWidgetThreshold> thresholds = ColorThresholds(widget, target);
        WidgetLabel("變色門檻", "Color thresholds");
        for (int i = 0; i < thresholds.Count; i++)
        {
            int index = i;
            MediaWidgetThreshold threshold = thresholds[index];
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            var value = new TextBox
            {
                Text = threshold.Value.ToString("0.###", CultureInfo.CurrentCulture),
                Padding = new Thickness(7, 6, 7, 6), MinHeight = 34, FontSize = 12,
                Foreground = (Brush)FindResource("TextBrush"),
                Background = (Brush)FindResource("EditorRailBrush"),
                BorderBrush = new SolidColorBrush(Color.FromRgb(53, 69, 74)),
            };
            string id = widget.Id;
            AutomationProperties.SetName(value, LocalizationManager.Text("門檻數值", "Threshold value"));
            value.LostKeyboardFocus += (_, _) =>
            {
                if (_selectedWidgetId != id) return;
                if (double.TryParse(value.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double number)
                    && double.IsFinite(number))
                    UpdateThreshold(target, index, entry => entry with { Value = number });
                else
                {
                    IReadOnlyList<MediaWidgetThreshold> current = SelectedWidget is MediaWidget selected
                        ? ColorThresholds(selected, target) : thresholds;
                    value.Text = (index < current.Count ? current[index].Value : threshold.Value)
                        .ToString("0.###", CultureInfo.CurrentCulture);
                }
            };
            var color = CreateColorField(threshold.Color,
                next => UpdateThreshold(target, index, entry => entry with { Color = next }));
            color.Margin = new Thickness(5, 0, 3, 0);
            var remove = new Button
            {
                Content = "×", ToolTip = LocalizationManager.Text("移除", "Remove"),
                Style = (Style)FindResource("InspectorAction"), Padding = new Thickness(0),
                Tag = target + ".RemoveThreshold",
            };
            remove.Click += (_, _) =>
            {
                if (_selectedWidgetId != id) return;
                ChangeWidget(entry => WithColorThresholds(entry, target,
                    ColorThresholds(entry, target).Where((_, position) => position != index)), true);
            };
            Grid.SetColumn(color, 1); Grid.SetColumn(remove, 2);
            row.Children.Add(value); row.Children.Add(color); row.Children.Add(remove);
            WidgetFieldPanel.Children.Add(row);
        }
        var add = new Button
        {
            Content = LocalizationManager.Text("新增門檻", "Add threshold"),
            Style = (Style)FindResource("InspectorAction"), Tag = target + ".AddThreshold",
            IsEnabled = thresholds.Count < 8, Margin = new Thickness(0, 7, 0, 11),
        };
        add.Click += (_, _) =>
        {
            if (_selectedWidgetId != widget.Id || SelectedWidget is not MediaWidget selected
                || ColorThresholds(selected, target).Count >= 8) return;
            double maximum = target switch
            {
                WidgetColorTarget.Inner => selected.Style.InnerMaximum,
                WidgetColorTarget.Center => MetricChoices.FirstOrDefault(source => source.Key ==
                    (string.IsNullOrEmpty(selected.Style.CenterMetric) ? selected.Metric : selected.Style.CenterMetric))?.Maximum ?? selected.Maximum,
                _ => selected.Maximum,
            };
            ChangeWidget(entry => WithColorThresholds(entry, target,
                ColorThresholds(entry, target).Append(new MediaWidgetThreshold
                {
                    Value = maximum * 0.8, Color = "#ffcc66",
                })), true);
        };
        WidgetFieldPanel.Children.Add(add);
    }

    private void UpdateThreshold(WidgetColorTarget target, int index,
        Func<MediaWidgetThreshold, MediaWidgetThreshold> change) =>
        ChangeWidget(entry => WithColorThresholds(entry, target,
            ColorThresholds(entry, target).Select((threshold, position) =>
                position == index ? change(threshold) : threshold)));
}
