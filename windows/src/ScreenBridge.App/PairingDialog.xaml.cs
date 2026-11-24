
namespace ScreenBridge.App;

public partial class PairingDialog : Window
{
    internal PairingDialog(string deviceName, string pairingCode)
    {
        InitializeComponent();
        var name = new VirtualDeckMarquee(deviceName, 16, FontWeights.SemiBold,
            (System.Windows.Media.Brush)FindResource("EditorInkBrush"));
        DeviceNameHost.Child = name;
        DeviceNameHost.ToolTip = deviceName;
        RequestText.Text = LocalizationManager.Text("要求配對", "wants to pair");
        void FitName()
        {
            if (PairingHeader.ActualWidth <= 0) return;
            name.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            RequestText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            DeviceNameHost.Width = Math.Max(1, Math.Min(name.DesiredSize.Width,
                PairingHeader.ActualWidth - RequestText.DesiredSize.Width - 23));
        }
        PairingHeader.SizeChanged += (_, _) => FitName();
        Loaded += (_, _) => FitName();
        System.Windows.Automation.AutomationProperties.SetName(
            PairingHeader, deviceName + " " + RequestText.Text);
        PairingCodeDigits.ItemsSource = pairingCode.Select(digit => digit.ToString());
        System.Windows.Automation.AutomationProperties.SetName(
            PairingCodeDigits,
            LocalizationManager.Text("配對碼 ", "Pairing code ")
                + string.Join(" ", pairingCode.ToCharArray()));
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
