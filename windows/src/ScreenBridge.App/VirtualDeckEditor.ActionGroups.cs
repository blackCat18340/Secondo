using System.Windows;
using System.Windows.Controls;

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
/// Picks the look of one row in the action list: a trigger heading, an
/// action under it, or the row that adds another action to that trigger.
/// </summary>
internal sealed class ActionRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? GroupTemplate { get; set; }

    public DataTemplate? ActionTemplate { get; set; }

    public DataTemplate? AddTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        _ = container;
        return item switch
        {
            VirtualDeckEditor.ActionGroupRow => GroupTemplate,
            VirtualDeckEditor.ActionAddRow => AddTemplate,
            _ => ActionTemplate,
        };
    }
}

public partial class VirtualDeckEditor
{
    /// <summary>
    /// One of the three presses a key answers, with whatever actions are on
    /// it. The three are always shown, empty or not: the set is closed and
    /// a key cannot have two of the same, so there is nothing to create and
    /// an empty one is where the first action of that press goes. Stream
    /// Deck's Key Logic and Touch Portal's On Press / On Hold both lay the
    /// slots out this way.
    /// </summary>
    internal sealed class ActionGroupRow(string press, string name, int count)
    {
        internal string Press { get; } = press;

        public string Name { get; } = name;

        public string Count { get; } = count == 0 ? string.Empty : count.ToString();
    }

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

    /// <summary>The list as it is shown: heading, its actions, its add row,
    /// three times over.</summary>
    private object[] ActionRows()
    {
        if (_selected == null) return [];
        var rows = new List<object>();
        foreach (string press in PressOrder)
        {
            VirtualDeckAction[] inGroup = [.. _selected.Actions.Where(action => PressKey(action) == press)];
            rows.Add(new ActionGroupRow(press, PressHeading(press), inGroup.Length));
            foreach (VirtualDeckAction action in inGroup) rows.Add(new ActionListEntry(this, action));
            rows.Add(new ActionAddRow(press));
        }
        return [.. rows];
    }

    /// <summary>Whether this action has a neighbour to trade places with
    /// inside its own group.</summary>
    private bool CanMoveAction(VirtualDeckAction action, int delta)
    {
        if (_selected == null) return false;
        string press = PressKey(action);
        VirtualDeckAction[] siblings = [.. _selected.Actions.Where(entry => PressKey(entry) == press)];
        int at = Array.IndexOf(siblings, action);
        return at >= 0 && at + delta >= 0 && at + delta < siblings.Length;
    }

    /// <summary>Which trigger a dropped or added action belongs to.</summary>
    private static string PressOfRow(object? row) => row switch
    {
        ActionGroupRow group => group.Press,
        ActionAddRow add => add.Press,
        ActionListEntry entry => PressKey(entry.Action),
        _ => VirtualDeckAction.SinglePress,
    };
}
