using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace ScreenBridge.App;

/// <summary>
/// One coloured band of a monitor key: above this reading, that colour.
/// </summary>
internal sealed class MonitorThresholdRow : INotifyPropertyChanged
{
    private string _over = string.Empty;
    private string _colour = string.Empty;

    public string Over
    {
        get => _over;
        set => Set(ref _over, value);
    }

    public string Colour
    {
        get => _colour;
        set => Set(ref _colour, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set(ref string field, string value, [CallerMemberName] string? name = null)
    {
        value ??= string.Empty;
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public partial class VirtualDeckEditor
{
    /// <summary>
    /// How many bands one key may carry. The settings dictionary is free
    /// form, so this is only a sanity limit, not a format restriction.
    /// </summary>
    internal const int MaxMonitorThresholds = 12;

    private readonly ObservableCollection<MonitorThresholdRow> _thresholds = [];
    private bool _loadingThresholds;

    /// <summary>Reads threshold1/thresholdColor1, threshold2/… into the table.</summary>
    private void LoadThresholds(VirtualDeckAction action)
    {
        _loadingThresholds = true;
        try
        {
            foreach (MonitorThresholdRow row in _thresholds) row.PropertyChanged -= Threshold_Changed;
            _thresholds.Clear();
            for (int index = 1; index <= MaxMonitorThresholds; index++)
            {
                string over = Setting(action, $"threshold{index}");
                string colour = Setting(action, $"thresholdColor{index}");
                if (over.Length == 0 && colour.Length == 0) continue;
                Add(new MonitorThresholdRow { Over = over, Colour = colour });
            }
            if (_thresholds.Count == 0) Add(new MonitorThresholdRow());
        }
        finally
        {
            _loadingThresholds = false;
        }
        ShowThresholdRoom();

        void Add(MonitorThresholdRow row)
        {
            row.PropertyChanged += Threshold_Changed;
            _thresholds.Add(row);
        }
    }

    /// <summary>Writes the table back, and clears the keys it no longer uses.</summary>
    private void SaveThresholds(VirtualDeckAction action)
    {
        MonitorThresholdRow[] rows = _thresholds
            .Where(row => row.Over.Trim().Length > 0 || row.Colour.Trim().Length > 0)
            .ToArray();
        for (int index = 1; index <= MaxMonitorThresholds; index++)
        {
            if (index <= rows.Length)
            {
                action.Settings[$"threshold{index}"] = rows[index - 1].Over.Trim();
                action.Settings[$"thresholdColor{index}"] = rows[index - 1].Colour.Trim();
            }
            else
            {
                action.Settings.Remove($"threshold{index}");
                action.Settings.Remove($"thresholdColor{index}");
            }
        }
    }

    private void Threshold_Changed(object? sender, PropertyChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_loadingThresholds) return;
        MonitorEditor_Changed(ThresholdList, new RoutedEventArgs());
    }

    private void AddThreshold_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_thresholds.Count >= MaxMonitorThresholds) return;
        // A new band starts above the highest one already set, which is the
        // only place a new band is ever wanted.
        double highest = _thresholds
            .Select(row => double.TryParse(row.Over, NumberStyles.Float,
                CultureInfo.InvariantCulture, out double value) ? value : double.NaN)
            .Where(double.IsFinite)
            .DefaultIfEmpty(double.NaN)
            .Max();
        var added = new MonitorThresholdRow
        {
            Over = double.IsFinite(highest)
                ? (highest + 5).ToString(CultureInfo.InvariantCulture)
                : string.Empty,
            Colour = "#FF5577",
        };
        added.PropertyChanged += Threshold_Changed;
        _thresholds.Add(added);
        ShowThresholdRoom();
        Threshold_Changed(this, new PropertyChangedEventArgs(nameof(MonitorThresholdRow.Over)));
    }

    private void RemoveThreshold_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not FrameworkElement element
            || element.DataContext is not MonitorThresholdRow row) return;
        row.PropertyChanged -= Threshold_Changed;
        _thresholds.Remove(row);
        // The table never disappears entirely; an empty row is the invitation.
        if (_thresholds.Count == 0)
        {
            var blank = new MonitorThresholdRow();
            blank.PropertyChanged += Threshold_Changed;
            _thresholds.Add(blank);
        }
        ShowThresholdRoom();
        Threshold_Changed(this, new PropertyChangedEventArgs(nameof(MonitorThresholdRow.Over)));
    }

    private void ThresholdColour_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not FrameworkElement element
            || element.DataContext is not MonitorThresholdRow row) return;
        string start = row.Colour.Trim().Length == 7 ? row.Colour.Trim()
            : _selected?.Color ?? "#FFFFFF";
        if (ChooseColor(start) is string chosen) row.Colour = chosen;
    }

    private void ShowThresholdRoom()
    {
        AddThresholdButton.Visibility = _thresholds.Count < MaxMonitorThresholds
            ? Visibility.Visible : Visibility.Collapsed;
        MonitorThresholdSection.Tag = LocalizationManager.Text(
            $"{_thresholds.Count(Filled)} 段",
            $"{_thresholds.Count(Filled)} bands");

        static bool Filled(MonitorThresholdRow row) =>
            row.Over.Trim().Length > 0 && row.Colour.Trim().Length > 0;
    }
}
