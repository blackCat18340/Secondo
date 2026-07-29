using System.Windows;

namespace ScreenBridge.App;

internal enum AccessoryMode
{
    Display,
    Touchpad,
}

public partial class AddModeDialog : Window
{
    internal AddModeDialog(
        bool canAddDisplay,
        bool canAddTouchpad)
    {
        InitializeComponent();
        DisplayModeButton.IsEnabled = canAddDisplay;
        TouchpadModeButton.IsEnabled = canAddTouchpad;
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

    private void CancelButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        DialogResult = false;
    }
}
