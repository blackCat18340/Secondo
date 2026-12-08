namespace Secondo.App;

internal sealed class ActionRowSelectableConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        value is VirtualDeckEditor.ActionListEntry;

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

internal sealed class ActionIconFontConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        value is string icon && icon.Length is > 0 and <= 2 ? icon : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

internal sealed class ActionRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? ActionTemplate { get; set; }

    public DataTemplate? AddTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        _ = container;
        return item switch
        {
            VirtualDeckEditor.ActionAddRow => AddTemplate,
            _ => ActionTemplate,
        };
    }
}

public partial class VirtualDeckEditor
{
    internal sealed class ActionAddRow(string press)
    {
        internal string Press { get; } = press;
    }

    private static readonly string[] PressOrder =
    [
        VirtualDeckAction.SinglePress,
        VirtualDeckAction.DoublePress,
        VirtualDeckAction.LongPress,
    ];

    internal static string PressHeading(string press) => press switch
    {
        VirtualDeckAction.DoublePress => LocalizationManager.Text("雙擊", "Double press"),
        VirtualDeckAction.LongPress => LocalizationManager.Text("長按", "Long press"),
        _ => LocalizationManager.Text("單擊", "Single press"),
    };

    private static string PressKey(VirtualDeckAction action) =>
        string.IsNullOrWhiteSpace(action.Press)
            ? VirtualDeckAction.SinglePress
            : action.Press.Trim().ToLowerInvariant() switch
            {
                VirtualDeckAction.DoublePress => VirtualDeckAction.DoublePress,
                VirtualDeckAction.LongPress => VirtualDeckAction.LongPress,
                _ => VirtualDeckAction.SinglePress,
            };

    private string _actionPress = VirtualDeckAction.SinglePress;

    private object[] TrayRows()
    {
        if (_selected == null) return [];
        return [.. _selected.Actions.Where(action => PressKey(action) == _actionPress)
            .Select(action => (object)new ActionListEntry(this, action)), new ActionAddRow(_actionPress)];
    }

    private void RefreshPressMarks()
    {
        if (PressMarksPanel == null) return;
        PressMarksPanel.Children.Clear();
        if (_selected == null) return;
        Brush muted = (Brush)FindResource("EditorMutedBrush");
        foreach (string press in PressOrder)
        {
            bool on = press == _actionPress;
            int count = _selected.Actions.Count(action => PressKey(action) == press);
            Brush ink = on ? (Brush)FindResource("EditorInkBrush") : muted;
            var marks = new Canvas { Width = 15, Height = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            void Dot(double x)
            {
                var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = ink };
                Canvas.SetLeft(dot, x);
                Canvas.SetTop(dot, 4);
                marks.Children.Add(dot);
            }
            switch (press)
            {
                case VirtualDeckAction.DoublePress:
                    Dot(1); Dot(9);
                    break;
                case VirtualDeckAction.LongPress:
                    Dot(1);
                    var hold = new System.Windows.Shapes.Rectangle { Width = 7, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = ink };
                    Canvas.SetLeft(hold, 8);
                    Canvas.SetTop(hold, 5.5);
                    marks.Children.Add(hold);
                    break;
                default:
                    Dot(4.5);
                    break;
            }
            var face = new Grid { Width = 34, Height = 30 };
            face.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = on ? new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3D)) : Brushes.Transparent,
            });
            face.Children.Add(marks);
            if (count > 0)
            {
                face.Children.Add(new TextBlock
                {
                    Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    FontSize = 10,
                    Foreground = on ? (Brush)FindResource("AccentBrush") : muted,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 1, 4, 0),
                });
            }
            var mark = new Button
            {
                Content = face,
                Tag = press,
                Width = 36,
                Height = 32,
                Margin = new Thickness(2, 0, 0, 0),
                Style = (Style)FindResource("BareIconButton"),
                ToolTip = PressHeading(press),
                AllowDrop = true,
            };
            System.Windows.Automation.AutomationProperties.SetName(mark, PressHeading(press));
            mark.Click += PressMark_Click;
            mark.Drop += PressMark_Drop;
            PressMarksPanel.Children.Add(mark);
        }
    }

    private void PressMark_Click(object sender, RoutedEventArgs args)
    {
        if (_selected == null || sender is not Button { Tag: string press }) return;
        _actionPress = press;
        RefreshActions(-1);
        args.Handled = true;
    }

    private void PressMark_Drop(object sender, DragEventArgs args)
    {
        if (_selected == null || sender is not Button { Tag: string press }
            || args.Data.GetData("Secondo.EditorAction") is not VirtualDeckAction action
            || !_selected.Actions.Contains(action)) return;
        MoveActionToPress(action, press);
        args.Effects = DragDropEffects.Move;
        args.Handled = true;
    }

    private void MoveActionToPress(VirtualDeckAction action, string press)
    {
        if (_selected == null || PressKey(action) == press) return;
        action.Press = press;
        _selected.Actions.Remove(action);
        _selected.Actions.Insert(Math.Clamp(LastIndexOfPress(press) + 1, 0, _selected.Actions.Count), action);
        RefreshActions(_selected.Actions.IndexOf(action));
        SyncLegacyAction();
        RenderDeck();
    }

    private static string PressOfRow(object? row) => row switch
    {
        ActionAddRow add => add.Press,
        ActionListEntry entry => PressKey(entry.Action),
        _ => VirtualDeckAction.SinglePress,
    };
}
