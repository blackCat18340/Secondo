
namespace ScreenBridge.App;

public partial class PairingDialog : Window
{
    internal PairingDialog(string deviceName, string pairingCode)
    {
        InitializeComponent();
        DescriptionText.Text = deviceName;
        PairingCodeText.Text = pairingCode;
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    internal bool RememberDevice =>
        RememberDeviceCheckBox.IsChecked == true;

    private void PairButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        DialogResult = true;
    }
}
