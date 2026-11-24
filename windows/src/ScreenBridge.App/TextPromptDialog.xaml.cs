namespace ScreenBridge.App;

/// <summary>
/// Asks for one short string. Used for naming a saved layout, where a full
/// dialog would be more ceremony than the question deserves.
/// </summary>
public partial class TextPromptDialog : Window
{
    internal TextPromptDialog(string title, string label, string initial)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        LabelText.Text = label;
        ValueBox.Text = initial;
        Value = initial;
        Loaded += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
    }

    internal string Value { get; private set; }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    private void ValueBox_KeyDown(object sender, KeyEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.Key == Key.Enter)
        {
            eventArgs.Handled = true;
            Accept_Click(sender, new RoutedEventArgs());
        }
        else if (eventArgs.Key == Key.Escape)
        {
            eventArgs.Handled = true;
            DialogResult = false;
        }
    }

    private void Accept_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        string value = ValueBox.Text.Trim();
        if (value.Length == 0)
        {
            return;
        }
        Value = value;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        DialogResult = false;
    }
}
