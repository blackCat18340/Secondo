using Microsoft.Win32;

namespace ScreenBridge.App;

public partial class VirtualDeckPluginManagerWindow : Window
{
    private readonly VirtualDeckStorage _storage;
    internal VirtualDeckPluginManagerWindow(
        IReadOnlyList<VirtualDeckPluginInfo>? previewPlugins = null,
        VirtualDeckStorage? storage = null)
    {
        _storage = storage ?? new();
        InitializeComponent();
        Refresh(previewPlugins);
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    private void Refresh(
        IReadOnlyList<VirtualDeckPluginInfo>? previewPlugins = null)
    {
        IReadOnlyList<VirtualDeckPluginInfo> plugins =
            previewPlugins ?? VirtualDeckPluginStore.LoadAll(_storage.Plugins);
        PluginList.ItemsSource = plugins;
        bool empty = plugins.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        // With nothing installed the list heading counts nothing; the empty
        // state is the whole message.
        ListHeader.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        InstallButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        PluginCountText.Text = plugins.Count.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private void InstallButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        var dialog = new OpenFileDialog
        {
            Filter = LocalizationManager.Text(
                "Deck 外掛|*.sbplugin;*.streamDeckPlugin|ScreenBridge 外掛|*.sbplugin|Stream Deck 外掛|*.streamDeckPlugin",
                "Deck plugins|*.sbplugin;*.streamDeckPlugin|ScreenBridge plugin|*.sbplugin|Stream Deck plugin|*.streamDeckPlugin"),
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            VirtualDeckPluginInfo plugin =
                VirtualDeckPluginStore.Install(dialog.FileName, _storage.Plugins);
            Refresh();
            StatusText.Text = LocalizationManager.Text(
                $"已安裝 {plugin.Name}",
                $"Installed {plugin.Name}");
        }
        catch (Exception error) when (error is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or System.Text.Json.JsonException)
        {
            MessageBox.Show(
                this,
                error.Message,
                (string)FindResource("VirtualDeck.PluginManager"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void RemovePlugin_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not FrameworkElement element
            || element.DataContext is not VirtualDeckPluginInfo plugin)
        {
            return;
        }
        MessageBoxResult answer = MessageBox.Show(
            this,
            LocalizationManager.Text(
                $"要移除 {plugin.Name} 嗎？",
                $"Remove {plugin.Name}?"),
            (string)FindResource("VirtualDeck.PluginManager"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }
        try { VirtualDeckPluginStore.Remove(plugin, _storage.Plugins); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(this, error.Message, (string)FindResource("VirtualDeck.PluginManager"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Refresh();
        StatusText.Text = LocalizationManager.Text(
            $"已移除 {plugin.Name}",
            $"Removed {plugin.Name}");
    }

    private void MarketplaceButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Process.Start(new ProcessStartInfo(
            "https://marketplace.elgato.com/stream-deck/plugins")
        {
            UseShellExecute = true,
        });
    }

    private void CloseButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Close();
    }
}
