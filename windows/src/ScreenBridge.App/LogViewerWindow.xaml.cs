using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ScreenBridge.App;

public partial class LogViewerWindow : Window
{
    private const string AllFilterValue = "\0";
    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
        },
    };
    private readonly ObservableCollection<LogLine> _entries = [];
    private readonly ICollectionView _view;
    private readonly DispatcherTimer _refreshTimer = new()
    {
        Interval = TimeSpan.FromSeconds(2),
    };
    private bool _loaded;
    private string _logSignature = string.Empty;

    internal LogViewerWindow()
    {
        InitializeComponent();
        _view = CollectionViewSource.GetDefaultView(_entries);
        _view.Filter = FilterEntry;
        LogList.ItemsSource = _view;
        TimeFilter.ItemsSource = CreateTimeFilters();
        TimeFilter.SelectedIndex = 0;
        _refreshTimer.Tick += (_, _) =>
        {
            if (LogList.SelectedItems.Count == 0
                && !string.Equals(
                    _logSignature,
                    GetLogSignature(),
                    StringComparison.Ordinal))
            {
                Reload();
            }
        };
        Loaded += (_, _) =>
        {
            Reload();
            _refreshTimer.Start();
        };
        Closed += (_, _) => _refreshTimer.Stop();
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    private void Reload()
    {
        string? component = SelectedFilterValue(ComponentFilter);
        string? session = SelectedFilterValue(SessionFilter);
        string? transport = SelectedFilterValue(TransportFilter);
        IReadOnlyList<DiagnosticLogEntry> entries =
            DiagnosticLog.ReadEntries();
        _logSignature = GetLogSignature();

        _loaded = false;
        _entries.Clear();
        foreach (DiagnosticLogEntry entry in entries)
        {
            _entries.Add(new LogLine(entry));
        }
        PopulateFilter(
            ComponentFilter,
            (string)FindResource("Logs.AllComponents"),
            _entries.Select(entry => entry.Component),
            component);
        PopulateFilter(
            SessionFilter,
            (string)FindResource("Logs.AllSessions"),
            _entries
                .Select(entry => entry.SessionId)
                .Where(value => !string.IsNullOrWhiteSpace(value))!,
            session,
            abbreviate: true);
        PopulateFilter(
            TransportFilter,
            (string)FindResource("Logs.AllTransports"),
            _entries
                .Select(entry => entry.Transport)
                .Where(value => !string.IsNullOrWhiteSpace(value))!,
            transport);
        _loaded = true;
        RefreshFilter();
        if (AutoScrollCheckBox.IsChecked == true
            && _view.Cast<object>().Any())
        {
            LogList.ScrollIntoView(_view.Cast<object>().Last());
        }
    }

    private static void PopulateFilter(
        ComboBox comboBox,
        string allLabel,
        IEnumerable<string> values,
        string? selectedValue,
        bool abbreviate = false)
    {
        var choices = new List<FilterChoice>
        {
            new(AllFilterValue, allLabel),
        };
        choices.AddRange(values
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .Select(value => new FilterChoice(
                value,
                abbreviate && value.Length > 16
                    ? value[..16]
                    : value)));
        comboBox.DisplayMemberPath = nameof(FilterChoice.DisplayName);
        comboBox.SelectedValuePath = nameof(FilterChoice.Value);
        comboBox.ItemsSource = choices;
        comboBox.SelectedValue = choices.Any(choice =>
                choice.Value.Equals(
                    selectedValue,
                    StringComparison.OrdinalIgnoreCase))
            ? selectedValue
            : AllFilterValue;
    }

    private bool FilterEntry(object item)
    {
        if (item is not LogLine line)
        {
            return false;
        }
        if (!IsLevelEnabled(line.Entry.Level))
        {
            return false;
        }
        if (!Matches(ComponentFilter, line.Component)
            || !Matches(SessionFilter, line.SessionId)
            || !Matches(TransportFilter, line.Transport))
        {
            return false;
        }
        if (TimeFilter.SelectedItem is TimeChoice time
            && !MatchesTime(line.Entry.TimestampUtc, time.Range))
        {
            return false;
        }

        string search = SearchBox.Text.Trim();
        return search.Length == 0
            || line.SearchText.Contains(
                search,
                StringComparison.CurrentCultureIgnoreCase);
    }

    private bool IsLevelEnabled(DiagnosticLogLevel level)
    {
        return level switch
        {
            DiagnosticLogLevel.Info => InfoFilter.IsChecked == true,
            DiagnosticLogLevel.Warning => WarningFilter.IsChecked == true,
            DiagnosticLogLevel.Error => ErrorFilter.IsChecked == true,
            DiagnosticLogLevel.Debug => DebugFilter.IsChecked == true,
            _ => false,
        };
    }

    private static bool Matches(ComboBox filter, string? value)
    {
        string? selected = SelectedFilterValue(filter);
        return selected == null
            || selected == AllFilterValue
            || string.Equals(
                selected,
                value,
                StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesTime(
        DateTimeOffset timestampUtc,
        LogTimeRange range)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        return range switch
        {
            LogTimeRange.All => true,
            LogTimeRange.LastHour =>
                timestampUtc >= DateTimeOffset.UtcNow - TimeSpan.FromHours(1),
            LogTimeRange.Today => timestampUtc.ToLocalTime().Date == now.Date,
            LogTimeRange.LastSevenDays =>
                timestampUtc >= DateTimeOffset.UtcNow - TimeSpan.FromDays(7),
            _ => true,
        };
    }

    private static string? SelectedFilterValue(ComboBox filter)
    {
        return filter.SelectedValue as string;
    }

    private void RefreshFilter()
    {
        if (!_loaded)
        {
            return;
        }
        _view.Refresh();
        int visible = _view.Cast<object>().Count();
        bool filtered = IsFilterActive();
        EntryCountText.Text = filtered
            ? string.Create(
                CultureInfo.CurrentCulture,
                $"{visible:N0} / {_entries.Count:N0}")
            : string.Create(
                CultureInfo.CurrentCulture,
                $"{_entries.Count:N0}");
        ClearFilterButton.Visibility = filtered
            ? Visibility.Visible
            : Visibility.Collapsed;
        AdvancedFilterButton.Foreground = IsAdvancedFilterActive()
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("TextBrush");
        EmptyText.Visibility = visible == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private bool IsAdvancedFilterActive()
    {
        return SelectedFilterValue(ComponentFilter) is string component
                && component != AllFilterValue
            || SelectedFilterValue(SessionFilter) is string session
                && session != AllFilterValue
            || SelectedFilterValue(TransportFilter) is string transport
                && transport != AllFilterValue
            || TimeFilter.SelectedItem is TimeChoice time
                && time.Range != LogTimeRange.All;
    }

    private bool IsFilterActive()
    {
        return SearchBox.Text.Trim().Length > 0
            || InfoFilter.IsChecked != true
            || WarningFilter.IsChecked != true
            || ErrorFilter.IsChecked != true
            || DebugFilter.IsChecked != true
            || IsAdvancedFilterActive();
    }

    private void ClearFilterButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        bool wasLoaded = _loaded;
        _loaded = false;
        try
        {
            SearchBox.Text = string.Empty;
            InfoFilter.IsChecked = true;
            WarningFilter.IsChecked = true;
            ErrorFilter.IsChecked = true;
            DebugFilter.IsChecked = true;
            ComponentFilter.SelectedIndex = 0;
            SessionFilter.SelectedIndex = 0;
            TransportFilter.SelectedIndex = 0;
            TimeFilter.SelectedIndex = 0;
        }
        finally
        {
            _loaded = wasLoaded;
        }
        RefreshFilter();
    }

    private void AdvancedFilterButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        AdvancedFilterPopup.IsOpen = !AdvancedFilterPopup.IsOpen;
    }

    private void LogMenuButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        OpenMenu(sender);
    }

    private static void OpenMenu(object sender)
    {
        if (sender is not Button button
            || button.ContextMenu is not ContextMenu menu)
        {
            return;
        }
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives
            .PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void FilterChanged(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        RefreshFilter();
    }

    private void FilterSelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        RefreshFilter();
    }

    private void SearchBox_TextChanged(
        object sender,
        TextChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        RefreshFilter();
    }

    private void LogList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        LogLine[] selected = LogList.SelectedItems
            .Cast<LogLine>()
            .ToArray();
        DetailsText.Text = string.Join(
            Environment.NewLine + Environment.NewLine,
            selected.Select(line => line.Details));
        DetailsPanel.Visibility = selected.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        CopyButton.IsEnabled = selected.Length > 0;
    }

    private void LatestButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        object? latest = _view.Cast<object>().LastOrDefault();
        if (latest != null)
        {
            LogList.ScrollIntoView(latest);
        }
    }

    private void CopyButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        string text = DetailsText.SelectionLength > 0
            ? DetailsText.SelectedText
            : string.Join(
                Environment.NewLine + Environment.NewLine,
                LogList.SelectedItems
                    .Cast<LogLine>()
                    .Select(line => line.Details));
        if (text.Length > 0)
        {
            Clipboard.SetText(text);
        }
    }

    private void LogList_KeyDown(
        object sender,
        KeyEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.Key == Key.C
            && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            CopyButton_Click(CopyButton, eventArgs);
            eventArgs.Handled = true;
        }
    }

    private void OpenFolderButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        try
        {
            Directory.CreateDirectory(DiagnosticLog.LogDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = DiagnosticLog.LogDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception error) when (
            error is IOException
                or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception)
        {
            ShowFileError(error);
        }
    }

    private async void ClearButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        MessageBoxResult result = MessageBox.Show(
            this,
            (string)FindResource("Logs.ClearConfirm"),
            (string)FindResource("Logs.Clear"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }
        await DiagnosticLog.ClearAsync();
        Reload();
    }

    private void ExportButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        DiagnosticLogEntry[] filtered = _view
            .Cast<LogLine>()
            .Select(line => line.Entry)
            .ToArray();
        var dialog = new SaveFileDialog
        {
            AddExtension = true,
            DefaultExt = ".zip",
            Filter = "ZIP archive (*.zip)|*.zip",
            FileName = $"ScreenBridge-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            if (File.Exists(dialog.FileName))
            {
                File.Delete(dialog.FileName);
            }
            using ZipArchive archive = ZipFile.Open(
                dialog.FileName,
                ZipArchiveMode.Create);
            ZipArchiveEntry logEntry = archive.CreateEntry(
                "screenbridge-logs.jsonl",
                CompressionLevel.Optimal);
            using (var writer = new StreamWriter(
                       logEntry.Open(),
                       new UTF8Encoding(false)))
            {
                foreach (DiagnosticLogEntry entry in filtered)
                {
                    writer.WriteLine(
                        JsonSerializer.Serialize(entry, ExportJsonOptions));
                }
            }

            ZipArchiveEntry systemEntry = archive.CreateEntry(
                "system.txt",
                CompressionLevel.Optimal);
            using var systemWriter = new StreamWriter(
                systemEntry.Open(),
                new UTF8Encoding(false));
            systemWriter.WriteLine($"Generated: {DateTimeOffset.Now:O}");
            systemWriter.WriteLine(
                $"ScreenBridge: {ScreenBridgeVersion.Current}");
            systemWriter.WriteLine(
                $"Windows: {Environment.OSVersion.VersionString}");
            systemWriter.WriteLine(
                $"Architecture: {RuntimeInformation.OSArchitecture}");
            systemWriter.WriteLine($"Entries: {filtered.Length}");
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException)
        {
            ShowFileError(error);
        }
    }

    private void ShowFileError(Exception error)
    {
        MessageBox.Show(
            this,
            LocalizationManager.Text(
                $"無法存取日誌檔案。\n\n{error.Message}",
                $"The log files could not be accessed.\n\n{error.Message}"),
            LocalizationManager.Text("日誌錯誤", "Log error"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private static string GetLogSignature()
    {
        try
        {
            if (!Directory.Exists(DiagnosticLog.LogDirectory))
            {
                return string.Empty;
            }
            return string.Join(
                '|',
                Directory
                    .EnumerateFiles(DiagnosticLog.LogDirectory, "*.jsonl")
                    .Select(path => new FileInfo(path))
                    .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(file => string.Create(
                        CultureInfo.InvariantCulture,
                        $"{file.Name}:{file.Length}:{file.LastWriteTimeUtc.Ticks}")));
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private void CloseButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Close();
    }

    private TimeChoice[] CreateTimeFilters()
    {
        return
        [
            new TimeChoice(
                (string)FindResource("Logs.AllTime"),
                LogTimeRange.All),
            new TimeChoice(
                (string)FindResource("Logs.LastHour"),
                LogTimeRange.LastHour),
            new TimeChoice(
                (string)FindResource("Logs.Today"),
                LogTimeRange.Today),
            new TimeChoice(
                (string)FindResource("Logs.SevenDays"),
                LogTimeRange.LastSevenDays),
        ];
    }

    private sealed record FilterChoice(string Value, string DisplayName)
    {
        public override string ToString()
        {
            return DisplayName;
        }
    }

    private sealed record TimeChoice(
        string DisplayName,
        LogTimeRange Range)
    {
        public override string ToString()
        {
            return DisplayName;
        }
    }

    private enum LogTimeRange
    {
        All,
        LastHour,
        Today,
        LastSevenDays,
    }

    private sealed class LogLine
    {
        private static readonly Brush WarningBrush = Freeze(0xF4, 0xB8, 0x60);
        private static readonly Brush ErrorBrush = Freeze(0xEF, 0x8C, 0x96);
        private static readonly Brush MutedBrush = Freeze(0x92, 0x9C, 0xA2);
        private static readonly Brush TextBrush = Freeze(0xF0, 0xF3, 0xF5);

        private static Brush Freeze(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(
                Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        internal LogLine(DiagnosticLogEntry entry)
        {
            Entry = entry;
            LevelLabel = entry.Level switch
            {
                DiagnosticLogLevel.Info => "Info",
                DiagnosticLogLevel.Warning => "Warning",
                DiagnosticLogLevel.Error => "Error",
                DiagnosticLogLevel.Debug => "Debug",
                _ => "Log",
            };
            // Info and debug are background noise, so only warnings and
            // errors get colour; the rest stays in the grey scale.
            LevelBrush = entry.Level switch
            {
                DiagnosticLogLevel.Warning => WarningBrush,
                DiagnosticLogLevel.Error => ErrorBrush,
                _ => Brushes.Transparent,
            };
            MessageBrush = entry.Level switch
            {
                DiagnosticLogLevel.Error => ErrorBrush,
                DiagnosticLogLevel.Debug => MutedBrush,
                _ => TextBrush,
            };
            LocalTime = entry.TimestampUtc
                .ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture);
            SearchText = string.Join(
                '\n',
                entry.Component,
                entry.Event,
                entry.Message,
                entry.SessionId,
                entry.DisplaySlot,
                entry.Transport,
                entry.ErrorCode,
                entry.ExceptionType);
            Details = BuildDetails(entry, LevelLabel, LocalTime);
        }

        internal DiagnosticLogEntry Entry { get; }

        public string LevelLabel { get; }

        public Brush LevelBrush { get; }

        public Brush MessageBrush { get; }

        public string LocalTime { get; }

        public string Component => Entry.Component;

        public string EventName => Entry.Event;

        public string Message => Entry.Message;

        public string? SessionId => Entry.SessionId;

        public string? Transport => Entry.Transport;

        internal string SearchText { get; }

        internal string Details { get; }

        private static string BuildDetails(
            DiagnosticLogEntry entry,
            string levelLabel,
            string localTime)
        {
            var builder = new StringBuilder();
            builder.Append(levelLabel)
                .Append(' ')
                .Append(localTime)
                .Append(" [")
                .Append(entry.Component)
                .Append("] [")
                .Append(entry.Event)
                .Append("] ")
                .AppendLine(entry.Message);
            Append(builder, "Run", entry.RunId);
            Append(
                builder,
                "Process",
                entry.ProcessId.ToString(CultureInfo.InvariantCulture));
            Append(builder, "Session", entry.SessionId);
            Append(builder, "Display", entry.DisplaySlot);
            Append(builder, "Device", entry.DeviceIdHash);
            Append(builder, "Transport", entry.Transport);
            Append(builder, "Error", entry.ErrorCode);
            Append(builder, "Exception", entry.ExceptionType);
            if (entry.DurationMs is double duration)
            {
                Append(
                    builder,
                    "Duration",
                    duration.ToString("F2", CultureInfo.InvariantCulture)
                        + " ms");
            }
            if (!string.IsNullOrWhiteSpace(entry.StackTrace))
            {
                builder.AppendLine().Append(entry.StackTrace);
            }
            return builder.ToString().TrimEnd();
        }

        private static void Append(
            StringBuilder builder,
            string name,
            string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                builder.Append(name).Append(": ").AppendLine(value);
            }
        }
    }
}
