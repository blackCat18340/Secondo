using System.IO;
using System.Text.Json;
using ScreenBridge.Windows.Display;

namespace ScreenBridge.App;

internal sealed class DisplaySettingsStore
{
    private const int CurrentFormatVersion = 1;
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "display-settings.json");

    private readonly object _gate = new();
    private readonly Dictionary<int, SavedDisplaySettings> _slots;
    private readonly Dictionary<string, int> _deviceRefreshRates;

    internal DisplaySettingsStore()
    {
        (_slots, _deviceRefreshRates) = Load();
    }

    internal SavedDisplaySettings? Find(int monitorIndex)
    {
        lock (_gate)
        {
            return _slots.TryGetValue(
                monitorIndex,
                out SavedDisplaySettings? settings)
                ? settings.Clone()
                : null;
        }
    }

    internal void Remember(SavedDisplaySettings settings)
    {
        if (!settings.IsValid())
        {
            throw new ArgumentOutOfRangeException(nameof(settings));
        }

        lock (_gate)
        {
            bool changed = false;
            if (!_slots.TryGetValue(
                    settings.MonitorIndex,
                    out SavedDisplaySettings? existing)
                || !existing.HasSameValues(settings))
            {
                _slots[settings.MonitorIndex] = settings.Clone();
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(settings.DeviceSerial)
                && (!_deviceRefreshRates.TryGetValue(
                        settings.DeviceSerial,
                        out int refreshRate)
                    || refreshRate != settings.RefreshRate))
            {
                _deviceRefreshRates[settings.DeviceSerial] =
                    settings.RefreshRate;
                changed = true;
            }
            if (changed)
            {
                Save();
            }
        }
    }

    internal int? FindDeviceRefreshRate(string deviceSerial)
    {
        if (string.IsNullOrWhiteSpace(deviceSerial))
        {
            return null;
        }
        lock (_gate)
        {
            return _deviceRefreshRates.TryGetValue(
                deviceSerial,
                out int refreshRate)
                ? refreshRate
                : null;
        }
    }

    internal void RememberDeviceRefreshRate(
        string deviceSerial,
        int refreshRate)
    {
        if (string.IsNullOrWhiteSpace(deviceSerial)
            || deviceSerial.Length > 512
            || refreshRate is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(refreshRate));
        }
        lock (_gate)
        {
            if (_deviceRefreshRates.TryGetValue(
                    deviceSerial,
                    out int existing)
                && existing == refreshRate)
            {
                return;
            }
            _deviceRefreshRates[deviceSerial] = refreshRate;
            Save();
        }
    }

    private static (
        Dictionary<int, SavedDisplaySettings> Slots,
        Dictionary<string, int> DeviceRefreshRates) Load()
    {
        try
        {
            if (!File.Exists(StorePath))
            {
                return CreateEmptyData();
            }

            string json = File.ReadAllText(StorePath);
            DisplaySettingsData? data =
                JsonSerializer.Deserialize<DisplaySettingsData>(json);
            if (data == null
                || data.FormatVersion != CurrentFormatVersion)
            {
                return CreateEmptyData();
            }

            data.Displays ??= new List<SavedDisplaySettings>();
            var slots = new Dictionary<int, SavedDisplaySettings>();
            var deviceRefreshRates =
                new Dictionary<string, int>(
                    StringComparer.OrdinalIgnoreCase);
            if (data.DeviceRefreshRates != null)
            {
                foreach (KeyValuePair<string, int> entry in
                         data.DeviceRefreshRates)
                {
                    if (!string.IsNullOrWhiteSpace(entry.Key)
                        && entry.Key.Length <= 512
                        && entry.Value is >= 1 and <= 1000)
                    {
                        deviceRefreshRates[entry.Key] = entry.Value;
                    }
                }
            }
            foreach (SavedDisplaySettings settings in data.Displays)
            {
                settings.DeviceSerial ??= string.Empty;
                settings.Codec = NormalizeCodec(settings.Codec);
                if (settings.IsValid())
                {
                    slots[settings.MonitorIndex] = settings.Clone();
                    if (!string.IsNullOrWhiteSpace(
                            settings.DeviceSerial))
                    {
                        deviceRefreshRates.TryAdd(
                            settings.DeviceSerial,
                            settings.RefreshRate);
                    }
                }
            }
            return (slots, deviceRefreshRates);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (JsonException)
        {
        }

        return CreateEmptyData();
    }

    private static string NormalizeCodec(string? codec)
    {
        return codec?.Equals(
                "hevc",
                StringComparison.OrdinalIgnoreCase) == true
            ? "hevc"
            : "h264";
    }

    private static (
        Dictionary<int, SavedDisplaySettings> Slots,
        Dictionary<string, int> DeviceRefreshRates) CreateEmptyData()
    {
        return (
            new Dictionary<int, SavedDisplaySettings>(),
            new Dictionary<string, int>(
                StringComparer.OrdinalIgnoreCase));
    }

    private void Save()
    {
        string? directory = Path.GetDirectoryName(StorePath);
        if (directory == null)
        {
            throw new InvalidOperationException(
                "The ScreenBridge settings directory is unavailable.");
        }

        Directory.CreateDirectory(directory);
        var data = new DisplaySettingsData
        {
            FormatVersion = CurrentFormatVersion,
            Displays = _slots.Values
                .OrderBy(settings => settings.MonitorIndex)
                .Select(settings => settings.Clone())
                .ToList(),
            DeviceRefreshRates =
                new Dictionary<string, int>(
                    _deviceRefreshRates,
                    StringComparer.OrdinalIgnoreCase),
        };
        string json = JsonSerializer.Serialize(
            data,
            new JsonSerializerOptions
            {
                WriteIndented = true,
            });
        string temporaryPath = StorePath + ".tmp";
        File.WriteAllText(temporaryPath, json);
        File.Move(temporaryPath, StorePath, overwrite: true);
    }

    private sealed class DisplaySettingsData
    {
        public DisplaySettingsData()
        {
        }

        public int FormatVersion { get; set; } = CurrentFormatVersion;

        public List<SavedDisplaySettings> Displays { get; set; } = new();

        public Dictionary<string, int> DeviceRefreshRates { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }
}

internal sealed class SavedDisplaySettings
{
    public SavedDisplaySettings()
    {
    }

    internal SavedDisplaySettings(
        int monitorIndex,
        int x,
        int y,
        int width,
        int height,
        int refreshRate,
        int orientation,
        int fixedOutput,
        bool isPrimary,
        int bitrateMbps,
        string codec,
        string deviceSerial,
        bool isNative,
        bool touchEnabled,
        int nativeWidth,
        int nativeHeight,
        int physicalWidthMm,
        int physicalHeightMm)
    {
        MonitorIndex = monitorIndex;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        RefreshRate = refreshRate;
        Orientation = orientation;
        FixedOutput = fixedOutput;
        IsPrimary = isPrimary;
        BitrateMbps = bitrateMbps;
        Codec = codec;
        DeviceSerial = deviceSerial;
        IsNative = isNative;
        TouchEnabled = touchEnabled;
        NativeWidth = nativeWidth;
        NativeHeight = nativeHeight;
        PhysicalWidthMm = physicalWidthMm;
        PhysicalHeightMm = physicalHeightMm;
    }

    public int MonitorIndex { get; set; }

    public int X { get; set; }

    public int Y { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public int RefreshRate { get; set; }

    public int Orientation { get; set; }

    public int FixedOutput { get; set; }

    public bool IsPrimary { get; set; }

    public int BitrateMbps { get; set; }

    public string Codec { get; set; } = "h264";

    public string DeviceSerial { get; set; } = string.Empty;

    public bool IsNative { get; set; }

    public bool TouchEnabled { get; set; } = true;

    public int NativeWidth { get; set; }

    public int NativeHeight { get; set; }

    public int PhysicalWidthMm { get; set; }

    public int PhysicalHeightMm { get; set; }

    internal bool IsValid()
    {
        bool nativeSizeValid =
            NativeWidth == 0 && NativeHeight == 0
            || NativeWidth is >= 320 and <= 8192
                && NativeHeight is >= 320 and <= 8192
                && (NativeWidth & 1) == 0
                && (NativeHeight & 1) == 0;
        bool physicalSizeValid =
            PhysicalWidthMm == 0 && PhysicalHeightMm == 0
            || PhysicalWidthMm is >= 10 and <= 2000
                && PhysicalHeightMm is >= 10 and <= 2000;
        bool dimensionsMatchNative =
            NativeWidth > 0
            && NativeHeight > 0
            && (Width == NativeWidth && Height == NativeHeight
                || Width == NativeHeight && Height == NativeWidth);
        bool selectedModeValid =
            IsBuiltInResolution(Width, Height)
            || IsNative && dimensionsMatchNative;
        return MonitorIndex is >= 0
            and < VirtualDisplayController.MaximumMonitors
            && Width is >= 320 and <= 8192
            && Height is >= 320 and <= 8192
            && (Width & 1) == 0
            && (Height & 1) == 0
            && RefreshRate is >= 1 and <= 1000
            && Orientation is >= 0 and <= 3
            && FixedOutput is >= 0 and <= 3
            && BitrateMbps is >= 1 and <= 1000
            && Codec is "h264" or "hevc"
            && DeviceSerial.Length <= 512
            && nativeSizeValid
            && physicalSizeValid
            && selectedModeValid;
    }

    internal static bool IsBuiltInResolution(int width, int height)
    {
        return (width, height) is
            (2560, 1600)
            or (2560, 1440)
            or (1920, 1200)
            or (1920, 1080)
            or (1600, 2560)
            or (1440, 2560)
            or (1200, 1920)
            or (1080, 1920);
    }

    internal SavedDisplaySettings Clone()
    {
        return new SavedDisplaySettings(
            MonitorIndex,
            X,
            Y,
            Width,
            Height,
            RefreshRate,
            Orientation,
            FixedOutput,
            IsPrimary,
            BitrateMbps,
            Codec,
            DeviceSerial,
            IsNative,
            TouchEnabled,
            NativeWidth,
            NativeHeight,
            PhysicalWidthMm,
            PhysicalHeightMm);
    }

    internal bool HasSameValues(SavedDisplaySettings other)
    {
        return MonitorIndex == other.MonitorIndex
            && X == other.X
            && Y == other.Y
            && Width == other.Width
            && Height == other.Height
            && RefreshRate == other.RefreshRate
            && Orientation == other.Orientation
            && FixedOutput == other.FixedOutput
            && IsPrimary == other.IsPrimary
            && BitrateMbps == other.BitrateMbps
            && Codec.Equals(
                other.Codec,
                StringComparison.OrdinalIgnoreCase)
            && DeviceSerial.Equals(
                other.DeviceSerial,
                StringComparison.OrdinalIgnoreCase)
            && IsNative == other.IsNative
            && TouchEnabled == other.TouchEnabled
            && NativeWidth == other.NativeWidth
            && NativeHeight == other.NativeHeight
            && PhysicalWidthMm == other.PhysicalWidthMm
            && PhysicalHeightMm == other.PhysicalHeightMm;
    }
}
