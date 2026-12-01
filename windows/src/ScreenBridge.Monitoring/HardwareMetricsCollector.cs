using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Monitoring;

public sealed class HardwareMetricsCollector : IDisposable
{
    private readonly Computer _computer = new();
    private readonly UpdateVisitor _visitor = new();
    private readonly Dictionary<string, NetworkSample> _network = new();
    private readonly HashSet<string> _failedHardware = new();
    private readonly HashSet<string> _requested;
    private readonly bool _readNetwork;
    private readonly bool _dynamic;
    private IHardware? _selectedGpu;
    private bool _opened;
    private bool _disposed;

    public static IReadOnlyList<HardwareSensorDescriptor> Discover()
    {
        using var collector = new HardwareMetricsCollector(
            [HardwareMetricKeys.ForSensor("catalog")]);
        return collector.Catalog();
    }

    public HardwareMetricsCollector(IEnumerable<string> metrics)
    {
        _requested = metrics.Where(metric => !string.IsNullOrEmpty(metric))
            .ToHashSet(StringComparer.Ordinal);
        _dynamic = _requested.Any(HardwareMetricKeys.IsDynamic);
        _computer.IsCpuEnabled = _dynamic || _requested.Any(metric => metric.StartsWith("cpu.", StringComparison.Ordinal));
        _computer.IsGpuEnabled = _dynamic || _requested.Any(metric => metric.StartsWith("gpu.", StringComparison.Ordinal));
        // LibreHardwareMonitor discovers Intel GPUs through its CPU group.
        _computer.IsCpuEnabled |= _computer.IsGpuEnabled;
        _computer.IsMemoryEnabled = _dynamic || _requested.Any(metric => metric.StartsWith("memory.", StringComparison.Ordinal));
        _computer.IsStorageEnabled = _dynamic || _requested.Any(metric => metric.StartsWith("storage.", StringComparison.Ordinal));
        _computer.IsMotherboardEnabled = _dynamic;
        _computer.IsControllerEnabled = _dynamic;
        _computer.IsNetworkEnabled = _dynamic;
        _computer.IsPsuEnabled = _dynamic;
        _computer.IsBatteryEnabled = _dynamic;
        _readNetwork = _dynamic || _requested.Any(metric => metric.StartsWith("network.", StringComparison.Ordinal));
        try
        {
            _computer.Open();
            _opened = true;
        }
        catch (Exception error)
        {
            DiagnosticLog.Warning(
                "HardwareMonitoringUnavailable",
                $"Hardware sensors could not be opened: {error.Message}");
        }
    }

    public IReadOnlyDictionary<string, double> Sample()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        if (_opened)
        {
            _selectedGpu ??= _computer.Hardware.FirstOrDefault(hardware =>
                hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd)
                ?? _computer.Hardware.FirstOrDefault(hardware =>
                    hardware.HardwareType == HardwareType.GpuIntel);
            foreach (IHardware hardware in _computer.Hardware)
            {
                if (!_dynamic
                    && hardware.HardwareType is (
                        HardwareType.GpuNvidia
                        or HardwareType.GpuAmd
                        or HardwareType.GpuIntel)
                    && !ReferenceEquals(hardware, _selectedGpu))
                {
                    continue;
                }
                try
                {
                    hardware.Accept(_visitor);
                    ReadHardware(hardware, values);
                    ReadDynamicSensors(hardware, values);
                }
                catch (Exception error)
                {
                    // An unavailable sensor must not stop a media panel.
                    if (_failedHardware.Add(hardware.Identifier.ToString()))
                    {
                        DiagnosticLog.Debug(
                            "HardwareSensorUnavailable",
                            $"Unable to read {hardware.Name}: {error.Message}");
                    }
                }
            }
        }
        if (_readNetwork)
        {
            try
            {
                ReadNetwork(values);
            }
            catch (NetworkInformationException)
            {
            }
        }
        if (_requested.Contains("battery.level") && BatteryLevel() is double level)
        {
            values["battery.level"] = level;
        }
        return values.Where(entry => _requested.Contains(entry.Key))
            .ToDictionary(entry => entry.Key, entry => entry.Value);
    }

    public IReadOnlyList<HardwareSensorDescriptor> Catalog()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened)
        {
            return [];
        }
        var result = new List<HardwareSensorDescriptor>();
        foreach (IHardware hardware in _computer.Hardware)
        {
            try
            {
                hardware.Accept(_visitor);
                foreach ((IHardware owner, ISensor sensor) in OwnedSensors(hardware))
                {
                    if (!sensor.Value.HasValue || !float.IsFinite(sensor.Value.Value))
                    {
                        continue;
                    }
                    (string unit, double minimum, double maximum) = SensorScale(sensor.SensorType);
                    result.Add(new HardwareSensorDescriptor(
                        HardwareMetricKeys.ForSensor(SensorIdentity(sensor)),
                        sensor.Name,
                        owner.Name,
                        GroupName(owner.HardwareType),
                        sensor.SensorType.ToString(),
                        unit,
                        minimum,
                        maximum));
                }
            }
            catch (Exception error)
            {
                if (_failedHardware.Add(hardware.Identifier.ToString()))
                {
                    DiagnosticLog.Debug(
                        "HardwareSensorDiscoveryFailed",
                        $"Unable to enumerate {hardware.Name}: {error.Message}");
                }
            }
        }
        AddNetworkDescriptors(result);
        // Numbered the way Explorer numbers files: Core #2 before Core #10.
        var logical = Comparer<string>.Create(StrCmpLogicalW);
        return result
            .DistinctBy(sensor => sensor.Key, StringComparer.Ordinal)
            .OrderBy(sensor => sensor.Group, logical)
            .ThenBy(sensor => sensor.Hardware, logical)
            .ThenBy(sensor => sensor.Name, logical)
            .Take(1024)
            .ToArray();
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string left, string right);

    /// <summary>
    /// The battery's charge as Windows reports it, the figure on the taskbar.
    /// LibreHardwareMonitor keeps the tag the battery had when it was opened,
    /// and Windows hands out a new one after sleep or a change of power
    /// source; from then on its readings stop moving. Null without a battery.
    /// </summary>
    private static double? BatteryLevel() =>
        GetSystemPowerStatus(out SystemPowerStatus status)
            && (status.BatteryFlag & 128) == 0 && status.BatteryLifePercent <= 100
                ? status.BatteryLifePercent
                : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    private static void ReadDynamicSensors(
        IHardware hardware,
        Dictionary<string, double> values)
    {
        foreach ((_, ISensor sensor) in OwnedSensors(hardware))
        {
            if (sensor.Value.HasValue && float.IsFinite(sensor.Value.Value))
            {
                values[HardwareMetricKeys.ForSensor(SensorIdentity(sensor))] =
                    sensor.Value.Value;
            }
        }
    }

    private static IEnumerable<(IHardware Owner, ISensor Sensor)> OwnedSensors(
        IHardware hardware)
    {
        foreach (ISensor sensor in hardware.Sensors)
        {
            yield return (hardware, sensor);
        }
        foreach (IHardware child in hardware.SubHardware)
        {
            foreach ((IHardware owner, ISensor sensor) in OwnedSensors(child))
            {
                yield return (owner, sensor);
            }
        }
    }

    private static string SensorIdentity(ISensor sensor) =>
        $"{sensor.Hardware.Identifier}|{sensor.Identifier}|{sensor.SensorType}";

    private static string GroupName(HardwareType type) => type switch
    {
        HardwareType.Cpu => "CPU",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
        HardwareType.Memory => "Memory",
        HardwareType.Storage => "Storage",
        HardwareType.Motherboard or HardwareType.SuperIO => "Motherboard",
        HardwareType.Network => "Network",
        HardwareType.Battery => "Battery",
        HardwareType.Psu => "Power supply",
        HardwareType.EmbeddedController => "Controller",
        _ => "Other",
    };

    private static (string Unit, double Minimum, double Maximum) SensorScale(
        SensorType type) => type switch
    {
        SensorType.Temperature => ("°C", 0, 100),
        SensorType.Load or SensorType.Control or SensorType.Level
            or SensorType.Humidity => ("%", 0, 100),
        SensorType.Clock => ("MHz", 0, 6000),
        SensorType.Power => ("W", 0, 500),
        SensorType.Voltage => ("V", 0, 20),
        SensorType.Current => ("A", 0, 100),
        SensorType.Fan => ("RPM", 0, 5000),
        SensorType.Flow => ("L/h", 0, 500),
        SensorType.Data => ("GB", 0, 128),
        SensorType.SmallData => ("MB", 0, 16384),
        SensorType.Throughput => ("B/s", 0, 1_000_000_000),
        SensorType.Frequency => ("Hz", 0, 1000),
        SensorType.Energy => ("mWh", 0, 100_000),
        SensorType.Noise => ("dBA", 0, 100),
        SensorType.Conductivity => ("µS/cm", 0, 10_000),
        _ => (string.Empty, 0, 100),
    };

    private static void AddNetworkDescriptors(List<HardwareSensorDescriptor> result)
    {
        result.Add(new HardwareSensorDescriptor(
            "network.download", "Download", "Active adapters", "Network",
            "Throughput", "Mbps", 0, 1000));
        result.Add(new HardwareSensorDescriptor(
            "network.upload", "Upload", "Active adapters", "Network",
            "Throughput", "Mbps", 0, 1000));
    }

    private static void ReadHardware(
        IHardware hardware,
        Dictionary<string, double> values)
    {
        ISensor[] sensors = Sensors(hardware).ToArray();
        switch (hardware.HardwareType)
        {
            case HardwareType.Cpu:
                Set(values, "cpu.usage", Named(
                    sensors,
                    SensorType.Load,
                    "CPU Total"));
                Set(values, "cpu.temperature", Preferred(
                    sensors,
                    SensorType.Temperature,
                    "CPU Package",
                    "Core Max",
                    "CPU (Tctl/Tdie)"));
                Set(values, "cpu.power", Positive(FirstNamed(
                    sensors,
                    SensorType.Power,
                    "CPU Package")));
                Set(values, "cpu.clock", Positive(Maximum(
                    sensors.Where(sensor => sensor.Name.Contains("Core",
                        StringComparison.OrdinalIgnoreCase)), SensorType.Clock)));
                break;
            case HardwareType.GpuNvidia:
            case HardwareType.GpuAmd:
            case HardwareType.GpuIntel:
                Set(values, "gpu.usage", FirstNamed(
                    sensors,
                    SensorType.Load,
                    "GPU Core",
                    "D3D 3D",
                    "GPU D3D 3D"));
                Set(values, "gpu.temperature", FirstNamed(
                    sensors,
                    SensorType.Temperature,
                    "GPU Core"));
                Set(values, "gpu.power", FirstNamed(
                    sensors,
                    SensorType.Power,
                    "GPU Package",
                    "GPU Power"));
                Set(values, "gpu.clock", Named(
                    sensors,
                    SensorType.Clock,
                    "GPU Core"));
                Set(values, "gpu.memory.usage", GpuMemoryUsage(sensors));
                break;
            case HardwareType.Memory:
                if (hardware.Identifier.ToString() != "/ram")
                {
                    break;
                }
                Set(values, "memory.usage", Named(
                    sensors,
                    SensorType.Load,
                    "Memory"));
                Set(values, "memory.used", Named(
                    sensors,
                    SensorType.Data,
                    "Memory Used"));
                Set(values, "memory.available", Named(
                    sensors,
                    SensorType.Data,
                    "Memory Available"));
                break;
            case HardwareType.Storage:
                Set(values, "storage.temperature", FirstNamed(
                    sensors,
                    SensorType.Temperature,
                    "Composite Temperature",
                    "Temperature",
                    "Temperature #1"));
                Set(values, "storage.usage", Named(
                    sensors,
                    SensorType.Load,
                    "Used Space"));
                break;
        }
    }

    private static IEnumerable<ISensor> Sensors(IHardware hardware)
    {
        foreach (ISensor sensor in hardware.Sensors)
        {
            yield return sensor;
        }
        foreach (IHardware child in hardware.SubHardware)
        {
            foreach (ISensor sensor in Sensors(child))
            {
                yield return sensor;
            }
        }
    }

    private static double? Named(
        IEnumerable<ISensor> sensors,
        SensorType type,
        string name)
    {
        return sensors.FirstOrDefault(sensor =>
            sensor.SensorType == type
            && sensor.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            && sensor.Value.HasValue && float.IsFinite(sensor.Value.Value))
            ?.Value;
    }

    private static double? Positive(double? value) => value > 0 ? value : null;

    private static double? GpuMemoryUsage(ISensor[] sensors)
    {
        double? load = Named(sensors, SensorType.Load, "GPU Memory");
        if (load.HasValue)
        {
            return load;
        }
        double? used = Named(sensors, SensorType.SmallData, "D3D Shared Memory Used");
        double? total = Named(sensors, SensorType.SmallData, "D3D Shared Memory Total");
        return used.HasValue && total > 0
            ? Math.Clamp(used.Value / total.Value * 100, 0, 100) : null;
    }

    private static double? Preferred(
        ISensor[] sensors,
        SensorType type,
        params string[] names)
    {
        return FirstNamed(sensors, type, names) ?? Maximum(sensors, type);
    }

    private static double? FirstNamed(
        ISensor[] sensors,
        SensorType type,
        params string[] names)
    {
        foreach (string name in names)
        {
            double? value = Named(sensors, type, name);
            if (value.HasValue)
            {
                return value;
            }
        }
        return null;
    }

    private static double? Maximum(
        IEnumerable<ISensor> sensors,
        SensorType type)
    {
        double[] values = sensors
            .Where(sensor => sensor.SensorType == type && sensor.Value.HasValue)
            .Select(sensor => (double)sensor.Value!.Value)
            .Where(double.IsFinite)
            .ToArray();
        return values.Length > 0 ? values.Max() : null;
    }

    private static void Set(
        Dictionary<string, double> values,
        string key,
        double? value)
    {
        if (value.HasValue && double.IsFinite(value.Value))
        {
            values[key] = Math.Max(values.GetValueOrDefault(key), value.Value);
        }
    }

    private void ReadNetwork(Dictionary<string, double> values)
    {
        long now = Stopwatch.GetTimestamp();
        double download = 0;
        double upload = 0;
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up
                || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback
                    or NetworkInterfaceType.Tunnel)
            {
                continue;
            }
            try
            {
                IPInterfaceStatistics statistics = adapter.GetIPStatistics();
                var sample = new NetworkSample(
                    now,
                    statistics.BytesReceived,
                    statistics.BytesSent);
                active.Add(adapter.Id);
                if (_network.TryGetValue(adapter.Id, out NetworkSample previous))
                {
                    double elapsed = (now - previous.Timestamp)
                        / (double)Stopwatch.Frequency;
                    if (elapsed > 0)
                    {
                        download += Math.Max(0, sample.Received - previous.Received)
                            * 8 / elapsed / 1_000_000;
                        upload += Math.Max(0, sample.Sent - previous.Sent)
                            * 8 / elapsed / 1_000_000;
                    }
                }
                _network[adapter.Id] = sample;
            }
            catch (NetworkInformationException)
            {
            }
        }
        foreach (string id in _network.Keys.Where(id => !active.Contains(id)).ToArray())
        {
            _network.Remove(id);
        }
        values["network.download"] = download;
        values["network.upload"] = upload;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try
        {
            _computer.Close();
        }
        catch (Exception error)
        {
            DiagnosticLog.Debug("HardwareMonitoringCloseFailed", error.Message);
        }
    }

    private readonly record struct NetworkSample(
        long Timestamp,
        long Received,
        long Sent);

    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer)
        {
            computer.Traverse(this);
        }

        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (IHardware child in hardware.SubHardware)
            {
                child.Accept(this);
            }
        }

        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }
}
