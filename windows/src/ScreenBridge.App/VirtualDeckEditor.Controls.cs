namespace ScreenBridge.App;

public partial class VirtualDeckEditor
{
    private static bool HasControlOperations(VirtualDeckAction action) => action.Type.ToLowerInvariant() switch
    {
        "appvolume" or "brightness" or "volume" => true,
        "spotify" => action.Value == "volume",
        "midi" => action.Value == "cc",
        _ => false,
    };

    private void UpdateControlOperationEditor(VirtualDeckAction? action)
    {
        ControlOperationPanel.Visibility = Visibility.Collapsed;
        if (_selected == null || action == null || !HasControlOperations(action)) return;
        bool updating = _updatingInspector;
        _updatingInspector = true;
        try
        {
            var choices = new List<ActionChoice>();
            if (_selected.Actions.Count == 1 || _selected.Control is VirtualDeckButton.FaderControl or VirtualDeckButton.DialControl)
            {
                choices.Add(Choice("fader", "滑桿", "Slider"));
                choices.Add(Choice("dial", "旋鈕", "Knob"));
            }
            choices.Add(Choice("set", "指定數值", "Set value"));
            if (action.Type is "appvolume" or "brightness" or "volume")
            {
                choices.Add(Choice("up", "增加", "Increase"));
                choices.Add(Choice("down", "減少", "Decrease"));
            }
            // The machine's mute is the keyboard's mute key, which toggles.
            if (action.Type == "volume") choices.Add(Choice("mute", "切換靜音", "Toggle mute"));
            if (action.Type == "appvolume")
            {
                choices.Add(Choice("toggleMute", "切換靜音", "Toggle mute"));
                choices.Add(Choice("mute", "靜音", "Mute"));
                choices.Add(Choice("unmute", "取消靜音", "Unmute"));
            }
            ControlOperationLabel.Text = LocalizationManager.Text("操作方式", "Control");
            if (ControlOperationComboBox.ItemsSource is not IEnumerable<ActionChoice> previous
                || !previous.Select(choice => (choice.Value, choice.Name)).SequenceEqual(choices.Select(choice => (choice.Value, choice.Name))))
                ControlOperationComboBox.ItemsSource = choices;
            ControlOperationComboBox.SelectedValue = _selected.Control is VirtualDeckButton.FaderControl or VirtualDeckButton.DialControl
                ? _selected.Control : action.Type is "spotify" or "midi" ? "set" : action.Value;
            ControlOperationPanel.Visibility = Visibility.Visible;
            ActionValueLabel.Visibility = ActionValueTextBox.Visibility = ActionChoiceComboBox.Visibility = Visibility.Collapsed;
            ActionsInspectorExpander.Visibility = Visibility.Visible;
        }
        finally { _updatingInspector = updating; }
    }

    private void ControlOperation_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingInspector || _selected == null || SelectedAction() is not VirtualDeckAction action
            || !HasControlOperations(action) || ControlOperationComboBox.SelectedValue is not string operation) return;
        string[] supported = ((IEnumerable<ActionChoice>)ControlOperationComboBox.ItemsSource).Select(choice => choice.Value).ToArray();
        if (!supported.Contains(operation)) return;
        bool continuous = operation is VirtualDeckButton.FaderControl or VirtualDeckButton.DialControl;
        _selected.Control = continuous ? operation : VirtualDeckButton.KeyControl;
        KeepDialSquare(_selected);
        action.Value = action.Type switch
        {
            "spotify" => "volume",
            "midi" => "cc",
            _ => continuous ? "set" : operation,
        };
        action.Settings.Remove("operation");
        if (continuous) action.Press = VirtualDeckAction.SinglePress;
        _selected.Toggle = false;
        _selected.Toggle = !continuous && VirtualDeckButtonSemantics.HasToggleState(_selected);
        SyncLegacyAction();
        RenderDeck();
        UpdateInspector();
    }

    /// <summary>
    /// A knob is round, so its key is square: 1×1 or 2×2, never a strip.
    /// A dial made from a taller or wider key keeps its shorter side.
    /// </summary>
    private static void KeepDialSquare(VirtualDeckButton key)
    {
        if (key.Control != VirtualDeckButton.DialControl) return;
        int side = Math.Min(key.ColumnSpan, key.RowSpan);
        (key.ColumnSpan, key.RowSpan) = (side, side);
    }
}
