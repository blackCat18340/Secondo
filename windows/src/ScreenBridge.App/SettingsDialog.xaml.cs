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
    private readonly string _initialLanguage;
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
        LanguageComboBox.ItemsSource =
        new LanguageChoice[]
        {
            new LanguageChoice(
                LocalizationManager.English,
                "English"),
            new LanguageChoice(
                LocalizationManager.TraditionalChinese,
                "繁體中文"),
        };
        LanguageComboBox.SelectedValue =
            LocalizationManager.Normalize(preferences.Language);
        _initialLanguage =
            LocalizationManager.Normalize(preferences.Language);
        LanguageComboBox.SelectionChanged +=
            LanguageComboBox_SelectionChanged;
        VersionText.Text = versionLabel;
        UpdateStatusText.Text = LocalizationManager.Text(
            $"目前版本 {versionLabel}",
            $"Current version: {versionLabel}");
    }

    internal ApplicationPreferences Preferences =>
        new()
        {
            RunInBackground =
                RunInBackgroundCheckBox.IsChecked == true,
            AutoDetectDevices =
                AutoDetectDevicesCheckBox.IsChecked == true,
            Language = LocalizationManager.Normalize(
                LanguageComboBox.SelectedValue as string),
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

    private void LanguageComboBox_SelectionChanged(
        object sender,
        System.Windows.Controls.SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        // Apply immediately so the dialog can stay open; Cancel puts the
        // previous language back.
        ApplyLanguage(
            LocalizationManager.Normalize(
                LanguageComboBox.SelectedValue as string));
    }

    private void ApplyLanguage(string language)
    {
        LocalizationManager.Apply(language);
        LanguageChanged?.Invoke(language);
        UpdateStatusText.Text = LocalizationManager.Text(
            $"目前版本 {VersionText.Text}",
            $"Current version: {VersionText.Text}");
    }

    internal event Action<string>? LanguageChanged;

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
        string selected = LocalizationManager.Normalize(
            LanguageComboBox.SelectedValue as string);
        if (!selected.Equals(
                _initialLanguage,
                StringComparison.OrdinalIgnoreCase))
        {
            ApplyLanguage(_initialLanguage);
        }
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
        CheckUpdateButton.Content = LocalizationManager.Text(
            "檢查中…",
            "Checking…");
        UpdateStatusText.Text = LocalizationManager.Text(
            "正在取得最新版本…",
            "Getting the latest release…");
        try
        {
            ReleaseInfo release =
                await UpdateService.GetLatestReleaseAsync();
            if (release.Version > _currentVersion)
            {
                _availableReleaseUri = release.PageUri;
                UpdateStatusText.Text = LocalizationManager.Text(
                    $"有新版本 {release.TagName} 可供下載。",
                    $"Version {release.TagName} is available.");
                CheckUpdateButton.Content = LocalizationManager.Text(
                    "前往下載",
                    "Download");
            }
            else
            {
                UpdateStatusText.Text = LocalizationManager.Text(
                    $"已是最新版本（{release.TagName}）。",
                    $"ScreenBridge is up to date ({release.TagName}).");
                CheckUpdateButton.Content = LocalizationManager.Text(
                    "再次檢查",
                    "Check again");
            }
        }
        catch (Exception error) when (
            error is HttpRequestException
                or TaskCanceledException
                or InvalidDataException)
        {
            UpdateStatusText.Text = LocalizationManager.Text(
                "目前無法連線至 GitHub，請稍後再試。",
                "Unable to reach GitHub. Try again later.");
            CheckUpdateButton.Content = LocalizationManager.Text(
                "重試",
                "Retry");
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
            UninstallStatusText.Text = LocalizationManager.Text(
                "目前是預覽或可攜版本，找不到解除安裝程式。",
                "The uninstaller is unavailable in this preview or portable build.");
            return;
        }

        MessageBoxResult confirmation = MessageBox.Show(
            this,
            LocalizationManager.Text(
                "確定要解除安裝 ScreenBridge？\n"
                    + "目前的串流會停止，顯示驅動程式也會一併移除。",
                "Uninstall ScreenBridge?\n"
                    + "Active streams will stop and the display driver will be removed."),
            LocalizationManager.Text(
                "解除安裝 ScreenBridge",
                "Uninstall ScreenBridge"),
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

    private void GetAndroidAppButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        try
        {
            var dialog = new AndroidAppDownloadDialog(
                ToolLocator.FindAndroidApk())
            {
                Owner = this,
            };
            ModalBlur.ShowDialog(dialog, DialogRoot);
        }
        catch (Exception error) when (
            error is FileNotFoundException
                or IOException
                or InvalidOperationException)
        {
            MessageBox.Show(
                this,
                error.Message,
                LocalizationManager.Text(
                    "無法取得 Android App",
                    "Unable to get the Android app"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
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

    private sealed record LanguageChoice(
        string Code,
        string DisplayName)
    {
        public override string ToString()
        {
            return DisplayName;
        }
    }
}
