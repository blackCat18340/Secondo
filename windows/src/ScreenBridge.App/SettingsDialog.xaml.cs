using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ScreenBridge.App;

public partial class SettingsDialog : Window
{
    private readonly Version _currentVersion;
    private Uri? _availableReleaseUri;

    internal SettingsDialog(
        ApplicationPreferences preferences,
        string versionLabel)
    {
        InitializeComponent();
        _currentVersion = ParseVersion(versionLabel);
        RunInBackgroundCheckBox.IsChecked =
            preferences.RunInBackground;
        AutoDetectDevicesCheckBox.IsChecked =
            preferences.AutoDetectDevices;
        VersionText.Text = versionLabel;
        UpdateStatusText.Text = $"目前版本 {versionLabel}";
    }

    internal ApplicationPreferences Preferences =>
        new()
        {
            RunInBackground =
                RunInBackgroundCheckBox.IsChecked == true,
            AutoDetectDevices =
                AutoDetectDevicesCheckBox.IsChecked == true,
        };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        IntPtr handle = new WindowInteropHelper(this).Handle;
        const int useImmersiveDarkMode = 20;
        const int windowCornerPreference = 33;
        const int systemBackdropType = 38;
        const int roundCorners = 2;
        const int acrylicBackdrop = 3;

        int darkMode = 1;
        _ = DwmSetWindowAttribute(
            handle,
            useImmersiveDarkMode,
            ref darkMode,
            sizeof(int));
        int corners = roundCorners;
        _ = DwmSetWindowAttribute(
            handle,
            windowCornerPreference,
            ref corners,
            sizeof(int));
        int backdrop = acrylicBackdrop;
        if (DwmSetWindowAttribute(
                handle,
                systemBackdropType,
                ref backdrop,
                sizeof(int)) == 0)
        {
            Background = Brushes.Transparent;
        }
    }

    private void SaveButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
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

    private async void CheckUpdateButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_availableReleaseUri != null)
        {
            OpenUri(_availableReleaseUri);
            return;
        }

        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = "檢查中…";
        UpdateStatusText.Text = "正在取得最新版本…";
        try
        {
            ReleaseInfo release =
                await UpdateService.GetLatestReleaseAsync();
            if (release.Version > _currentVersion)
            {
                _availableReleaseUri = release.PageUri;
                UpdateStatusText.Text =
                    $"有新版本 {release.TagName} 可供下載。";
                CheckUpdateButton.Content = "前往下載";
            }
            else
            {
                UpdateStatusText.Text =
                    $"已是最新版本（{release.TagName}）。";
                CheckUpdateButton.Content = "再次檢查";
            }
        }
        catch (Exception error) when (
            error is HttpRequestException
                or TaskCanceledException
                or InvalidDataException)
        {
            UpdateStatusText.Text =
                "目前無法連線至 GitHub，請稍後再試。";
            CheckUpdateButton.Content = "重試";
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void UninstallButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        string? uninstaller = FindUninstaller();
        if (uninstaller == null)
        {
            UninstallStatusText.Text =
                "目前是預覽或可攜版本，找不到解除安裝程式。";
            return;
        }

        MessageBoxResult confirmation = MessageBox.Show(
            this,
            "確定要解除安裝 ScreenBridge？\n"
                + "目前的串流會停止，顯示驅動程式也會一併移除。",
            "解除安裝 ScreenBridge",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = uninstaller,
            UseShellExecute = true,
        });
        System.Windows.Application.Current.Shutdown();
    }

    private static string? FindUninstaller()
    {
        DirectoryInfo? installationDirectory =
            Directory.GetParent(AppContext.BaseDirectory.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar));
        if (installationDirectory == null)
        {
            return null;
        }

        string uninstaller = Path.Combine(
            installationDirectory.FullName,
            "unins000.exe");
        return File.Exists(uninstaller)
            ? uninstaller
            : null;
    }

    private static void OpenUri(Uri uri)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = uri.AbsoluteUri,
            UseShellExecute = true,
        });
    }

    private static Version ParseVersion(string versionLabel)
    {
        string normalized = versionLabel.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(normalized, out Version? version))
        {
            return new Version();
        }

        return new Version(
            version.Major,
            version.Minor,
            Math.Max(0, version.Build),
            Math.Max(0, version.Revision));
    }
}
