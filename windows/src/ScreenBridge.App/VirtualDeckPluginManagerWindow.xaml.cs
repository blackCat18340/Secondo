using Microsoft.Win32;

namespace ScreenBridge.App;

public partial class VirtualDeckPluginManagerWindow : Window
{
    internal VirtualDeckPluginManagerWindow(
        IReadOnlyList<VirtualDeckPluginInfo>? previewPlugins = null)
    {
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
            previewPlugins ?? VirtualDeckPluginStore.LoadAll();
        PluginList.ItemsSource = plugins;
        PluginList.SelectedItem = null;
        EmptyState.Visibility = plugins.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        PluginCountText.Text = LocalizationManager.Text(
            $"{plugins.Count} 個",
            $"{plugins.Count} installed");
        RemoveButton.IsEnabled = false;
    }

    private void InstallButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        var dialog = new OpenFileDialog
        {
            Filter = "Deck plugins|*.sbplugin;*.streamDeckPlugin|ScreenBridge plugin|*.sbplugin|Stream Deck plugin|*.streamDeckPlugin",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            VirtualDeckPluginInfo plugin =
                VirtualDeckPluginStore.Install(dialog.FileName);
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

    private void RemoveButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (PluginList.SelectedItem is not VirtualDeckPluginInfo plugin)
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
        VirtualDeckPluginStore.Remove(plugin);
        Refresh();
        StatusText.Text = LocalizationManager.Text(
            $"已移除 {plugin.Name}",
            $"Removed {plugin.Name}");
    }

    private void PluginList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        RemoveButton.IsEnabled =
            PluginList.SelectedItem is VirtualDeckPluginInfo;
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
