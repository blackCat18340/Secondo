
namespace ScreenBridge.App;

internal enum AccessoryMode
{
    Display,
    Touchpad,
    MediaPanel,
    VirtualDeck,
}

public partial class AddModeDialog : Window
{
    internal AddModeDialog(
        bool canAddDisplay,
        bool canAddTouchpad,
        bool canAddMediaPanel,
        bool canAddVirtualDeck)
    {
        InitializeComponent();
        DisplayModeButton.IsEnabled = canAddDisplay;
        TouchpadModeButton.IsEnabled = canAddTouchpad;
        MediaPanelModeButton.IsEnabled = canAddMediaPanel;
        VirtualDeckModeButton.IsEnabled = canAddVirtualDeck;
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    internal AccessoryMode SelectedMode { get; private set; }

    private void DisplayModeButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        SelectedMode = AccessoryMode.Display;
        DialogResult = true;
    }

    private void TouchpadModeButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        SelectedMode = AccessoryMode.Touchpad;
        DialogResult = true;
    }

    private void MediaPanelModeButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        SelectedMode = AccessoryMode.MediaPanel;
        DialogResult = true;
    }

    private void VirtualDeckModeButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        SelectedMode = AccessoryMode.VirtualDeck;
        DialogResult = true;
    }

    private void CancelButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        DialogResult = false;
    }
}
