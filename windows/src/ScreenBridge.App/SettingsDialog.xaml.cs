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
        LanguageComboBox.SelectionChanged +=
            LanguageComboBox_SelectionChanged;
        StartWithWindowsCheckBox.IsChecked = StartupTaskService.IsEnabled();
        VersionText.Text = $"ScreenBridge {versionLabel}";
        AboutVersionText.Text = versionLabel;
        UpdateStatusText.Text = versionLabel;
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

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    private void LanguageComboBox_SelectionChanged(
        object sender,
        System.Windows.Controls.SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        // Settings apply as they change; there is no Save to wait for.
        ApplyLanguage(
            LocalizationManager.Normalize(
                LanguageComboBox.SelectedValue as string));
    }

    private void ApplyLanguage(string language)
    {
        LocalizationManager.Apply(language);
        LanguageChanged?.Invoke(language);
    }

    internal event Action<string>? LanguageChanged;

    private void ViewLogsButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        var viewer = new LogViewerWindow
        {
            Owner = this,
        };
        ModalBlur.ShowDialog(viewer, DialogRoot);
    }

    private void NavItem_Checked(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not System.Windows.Controls.RadioButton { Tag: string page }
            || GeneralPage == null)
        {
            return;
        }
        foreach (FrameworkElement candidate in new FrameworkElement[]
                 {
                     GeneralPage,
                     ApplicationPage,
                     DiagnosticsPage,
                     AboutPage,
                 })
        {
            candidate.Visibility = candidate.Name == page
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void StartWithWindowsCheckBox_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        ApplyStartWithWindows();
    }

    // Closing keeps what was changed: every setting applied as it was made.
    private void CloseButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        DialogResult = true;
    }

    private void ApplyStartWithWindows()
    {
        bool wanted = StartWithWindowsCheckBox.IsChecked == true;
        if (wanted == StartupTaskService.IsEnabled())
        {
            return;
        }

        bool changed = wanted
            ? StartupTaskService.TryEnable(out string error)
            : StartupTaskService.TryDisable(out error);
        if (changed)
        {
            return;
        }

        StartWithWindowsCheckBox.IsChecked = !wanted;
        MessageBox.Show(
            this,
            error,
            (string)FindResource("Settings.StartWithWindows"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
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
            UninstallStatusText.Visibility = Visibility.Visible;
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
