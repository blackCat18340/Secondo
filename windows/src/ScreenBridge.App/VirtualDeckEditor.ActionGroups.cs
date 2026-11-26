namespace ScreenBridge.App;

/// <summary>Whether a row in the action list is a thing to select.</summary>
internal sealed class ActionRowSelectableConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        value is VirtualDeckEditor.ActionListEntry;

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// The icon-font character an action's icon is, when it is one.
/// </summary>
/// <remarks>
/// Action icons come in two forms: drawn paths for the kinds that have their
/// own artwork, and Segoe Fluent characters for the rest. The row drew only
/// the first, so most actions showed an empty gutter where their icon should
/// have been. Path data is always long; a character is one or two.
/// </remarks>
internal sealed class ActionIconFontConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        value is string icon && icon.Length is > 0 and <= 2 ? icon : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Picks the look of one entry in a press's row of steps: a step, or the
/// slot that adds another.
/// </summary>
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
    /// <summary>The row that adds another action to one trigger.</summary>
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

    /// <summary>The press the sheet is showing; its press mark is raised.</summary>
    private string _actionPress = VirtualDeckAction.SinglePress;

    /// <summary>The steps as they are shown: the chosen press's, in the order
    /// they run, then the slot that adds another.</summary>
    private object[] TrayRows()
    {
        if (_selected == null) return [];
        return [.. _selected.Actions.Where(action => PressKey(action) == _actionPress)
            .Select(action => (object)new ActionListEntry(this, action)), new ActionAddRow(_actionPress)];
    }

    /// <summary>
    /// The three presses beside the key's name -- one tap, two taps, a tap
    /// held -- each with how many steps it holds. The one being edited is
    /// raised with its count in amber; dropping a step on another moves it
    /// there.
    /// </summary>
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

    /// <summary>A step dropped on another press runs on that press, last.</summary>
    private void PressMark_Drop(object sender, DragEventArgs args)
    {
        if (_selected == null || sender is not Button { Tag: string press }
            || args.Data.GetData("ScreenBridge.EditorAction") is not VirtualDeckAction action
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

    /// <summary>Which trigger a dropped or added action belongs to.</summary>
    private static string PressOfRow(object? row) => row switch
    {
        ActionAddRow add => add.Press,
        ActionListEntry entry => PressKey(entry.Action),
        _ => VirtualDeckAction.SinglePress,
    };
}
