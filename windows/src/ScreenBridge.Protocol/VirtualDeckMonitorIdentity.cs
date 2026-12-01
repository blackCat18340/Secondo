using System.Text;

namespace ScreenBridge.Protocol;

/// <summary>Sensor identity is independent of the key's size and sampled value.</summary>
public static class VirtualDeckMonitorIdentity
{
    private static readonly HashSet<string> DefaultLabels = new(new[]
    {
        "cpu.usage", "cpu.temperature", "cpu.power", "cpu.clock", "gpu.usage", "gpu.temperature",
        "gpu.power", "gpu.clock", "gpu.memory.usage", "memory.usage", "memory.used", "memory.available",
        "storage.temperature", "storage.usage", "network.download", "network.upload", "battery.level",
    }.SelectMany(metric => new[] { Label(metric), Label(metric, true), metric.Replace('.', ' ') }),
        StringComparer.OrdinalIgnoreCase);

    public static bool IsDefaultLabel(string label) => string.IsNullOrWhiteSpace(label) || DefaultLabels.Contains(label.Trim());

    public static string ResolveLabel(VirtualDeckAction action, string fallback, bool chinese)
    {
        string label = action.GetSetting("label", fallback);
        string mode = action.GetSetting("labelMode");
        // Repair legacy automatic captions, never explicitly customized names.
        if (mode != "custom" && !action.Value.StartsWith("sensor:", StringComparison.Ordinal)
            && (mode == "auto" || IsDefaultLabel(label))) return Label(action.Value, chinese);
        return label;
    }

    /// <summary>The hardware sensor a "sensor:" metric names, or null.</summary>
    public static string? SensorSource(string metric)
    {
        if (!metric.StartsWith("sensor:", StringComparison.Ordinal)) return null;
        try
        {
            string encoded = metric[7..].Replace('-', '+').Replace('_', '/');
            return Encoding.UTF8.GetString(Convert.FromBase64String(
                encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
        }
        catch (FormatException) { return null; }
    }

    /// <summary>
    /// A battery's charge level read through LibreHardwareMonitor, which
    /// stops updating once Windows retags the battery. battery.level reads
    /// the same figure from Windows directly.
    /// </summary>
    public static bool IsBatteryCharge(string metric) =>
        SensorSource(metric) is string source
            && source.StartsWith("/battery/", StringComparison.Ordinal)
            && source.EndsWith("/level/0|Level", StringComparison.Ordinal);

    public static string Icon(string metric)
    {
        string? decoded = metric.StartsWith("sensor:", StringComparison.Ordinal) ? SensorSource(metric) : metric;
        if (decoded == null) return "gauge";
        string source = decoded.ToLowerInvariant();
        if (source.Contains("gpu", StringComparison.Ordinal)) return "gpu";
        if (source.StartsWith("cpu", StringComparison.Ordinal) || source.Contains("/cpu", StringComparison.Ordinal)
            || source.Contains("/intelcpu", StringComparison.Ordinal) || source.Contains("/amdcpu", StringComparison.Ordinal)) return "cpu";
        if (source.StartsWith("memory", StringComparison.Ordinal) || source.Contains("/ram", StringComparison.Ordinal)) return "memory";
        if (source.StartsWith("network", StringComparison.Ordinal) || source.Contains("/network", StringComparison.Ordinal)) return "network";
        if (source.StartsWith("storage", StringComparison.Ordinal) || source.Contains("/hdd", StringComparison.Ordinal)
            || source.Contains("/ssd", StringComparison.Ordinal) || source.Contains("/nvme", StringComparison.Ordinal)) return "storage";
        if (source.Contains("/fan", StringComparison.Ordinal)) return "fan";
        if (source.Contains("battery", StringComparison.Ordinal)) return "battery";
        if (source.Contains("/power", StringComparison.Ordinal) || source.Contains("psu", StringComparison.Ordinal)) return "power";
        if (source.Contains("/temperature", StringComparison.Ordinal)) return "temperature";
        return "gauge";
    }

    public static string Label(string metric, bool chinese = false) => (metric.ToLowerInvariant(), chinese) switch
    {
        ("cpu.usage", false) => "CPU usage", ("cpu.usage", true) => "CPU 使用率",
        ("cpu.temperature", false) => "CPU temperature", ("cpu.temperature", true) => "CPU 溫度",
        ("gpu.usage", false) => "GPU usage", ("gpu.usage", true) => "GPU 使用率",
        ("gpu.temperature", false) => "GPU temperature", ("gpu.temperature", true) => "GPU 溫度",
        ("memory.usage", false) => "Memory usage", ("memory.usage", true) => "記憶體使用率",
        ("memory.used", false) => "Memory used", ("memory.used", true) => "已用記憶體",
        ("memory.available", false) => "Memory available", ("memory.available", true) => "可用記憶體",
        ("gpu.memory.usage", false) => "VRAM usage", ("gpu.memory.usage", true) => "顯示記憶體使用率",
        ("storage.temperature", false) => "Storage temperature", ("storage.temperature", true) => "儲存裝置溫度",
        ("storage.usage", false) => "Storage usage", ("storage.usage", true) => "儲存使用率",
        ("network.download", false) => "Download", ("network.download", true) => "下載速率",
        ("network.upload", false) => "Upload", ("network.upload", true) => "上傳速率",
        ("battery.level", false) => "Battery", ("battery.level", true) => "電池電量",
        (_, true) when metric.EndsWith(".power", StringComparison.Ordinal) => metric[..3].ToUpperInvariant() + " 功耗",
        (_, true) when metric.EndsWith(".clock", StringComparison.Ordinal) => metric[..3].ToUpperInvariant() + " 時脈",
        _ => string.Join(' ', metric.Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Length <= 3 ? part.ToUpperInvariant() : char.ToUpperInvariant(part[0]) + part[1..])),
    };

    /// <summary>
    /// The deck icon a reading wears, from the shared drawings.
    /// </summary>
    /// <remarks>
    /// A monitoring key used to draw one picture before a reading arrived --
    /// the key's own icon -- and a different one after, from the outlines
    /// below, in a different style. Same key, same sensor, two drawings. The
    /// shared set has all of these now, so both faces name the same file.
    /// </remarks>
    public static string DeckIcon(string metric) => Icon(metric) switch
    {
        "cpu" => "chip",
        "gpu" => "gpu",
        "memory" => "memory",
        "storage" => "storage",
        "network" => "network",
        "fan" => "fan",
        "battery" => "battery",
        "temperature" => "temperature",
        "power" => "power",
        _ => "gauge",
    };

    public static double? Statistic(
        IReadOnlyCollection<double> history,
        double? current,
        string statistic) => statistic.ToLowerInvariant() switch
    {
        "minimum" or "min" when history.Count > 0 => history.Min(),
        "maximum" or "max" when history.Count > 0 => history.Max(),
        "average" or "avg" when history.Count > 0 => history.Average(),
        _ => current,
    };

    public static string Unit(string metric) => metric switch
    {
        "cpu.temperature" or "gpu.temperature" or "storage.temperature" => "°C",
        "cpu.power" or "gpu.power" => " W",
        "cpu.clock" or "gpu.clock" => " MHz",
        "memory.used" or "memory.available" => " GB",
        "network.download" or "network.upload" => " Mbps",
        _ => metric.Length == 0 ? string.Empty : "%",
    };

    public static double Maximum(string metric) => metric switch
    {
        "cpu.temperature" or "gpu.temperature" or "storage.temperature" => 100,
        "cpu.power" => 250,
        "gpu.power" => 600,
        "cpu.clock" => 6000,
        "gpu.clock" => 3500,
        "memory.used" or "memory.available" => 64,
        "network.download" or "network.upload" => 1000,
        _ => 100,
    };


}
