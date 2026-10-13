using System.Text;

namespace ScreenBridge.Protocol;

/// <summary>Sensor identity is independent of the key's size and sampled value.</summary>
public static class VirtualDeckMonitorIdentity
{
    private static readonly HashSet<string> DefaultLabels = new(new[]
    {
        "cpu.usage", "cpu.temperature", "cpu.power", "cpu.clock", "gpu.usage", "gpu.temperature",
        "gpu.power", "gpu.clock", "gpu.memory.usage", "memory.usage", "memory.used", "memory.available",
        "storage.temperature", "storage.usage", "network.download", "network.upload",
    }.SelectMany(metric => new[] { Label(metric), Label(metric, true), metric.Replace('.', ' ') }),
        StringComparer.OrdinalIgnoreCase);

    public static bool IsDefaultLabel(string label) => string.IsNullOrWhiteSpace(label) || DefaultLabels.Contains(label.Trim());

    public static string ResolveLabel(VirtualDeckAction action, string fallback, bool chinese)
    {
        string label = action.Settings.GetValueOrDefault("label", fallback);
        string mode = action.Settings.GetValueOrDefault("labelMode", "");
        // Repair legacy automatic captions, never explicitly customized names.
        if (mode != "custom" && !action.Value.StartsWith("sensor:", StringComparison.Ordinal)
            && (mode == "auto" || IsDefaultLabel(label))) return Label(action.Value, chinese);
        return label;
    }

    public static string Icon(string metric)
    {
        string source = metric.ToLowerInvariant();
        if (source.StartsWith("sensor:", StringComparison.Ordinal))
        {
            try
            {
                string encoded = metric[7..].Replace('-', '+').Replace('_', '/');
                source = Encoding.UTF8.GetString(Convert.FromBase64String(
                    encoded.PadRight((encoded.Length + 3) / 4 * 4, '='))).ToLowerInvariant();
            }
            catch (FormatException) { return "gauge"; }
        }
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
        (_, true) when metric.EndsWith(".power", StringComparison.Ordinal) => metric[..3].ToUpperInvariant() + " 功耗",
        (_, true) when metric.EndsWith(".clock", StringComparison.Ordinal) => metric[..3].ToUpperInvariant() + " 時脈",
        _ => string.Join(' ', metric.Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Length <= 3 ? part.ToUpperInvariant() : char.ToUpperInvariant(part[0]) + part[1..])),
    };

    // Monoline, 24-unit outlines. The Android renderer uses these same outlines.
    public static string Path(string icon) => icon switch
    {
        "cpu" => "M6,6 L18,6 L18,18 L6,18 Z M9,9 L15,9 L15,15 L9,15 Z M9,3 L9,6 M15,3 L15,6 M9,18 L9,21 M15,18 L15,21 M3,9 L6,9 M3,15 L6,15 M18,9 L21,9 M18,15 L21,15",
        "gpu" => "M3,5 L21,5 L21,17 L3,17 Z M3,3 L3,21 M7,17 L7,20 L16,20 L16,17 M8,8 L14,8 L16,10 L16,13 L14,15 L8,15 L6,13 L6,10 Z M11,8 L11,15 M6,11.5 L16,11.5 M18,8 L19,8 M18,12 L19,12",
        "memory" => "M3,7 L21,7 L21,16 L3,16 Z M6,10 L9,10 L9,13 L6,13 Z M12,10 L15,10 L15,13 L12,13 Z M5,16 L5,19 M8,16 L8,19 M11,16 L11,19 M14,16 L14,19 M17,16 L17,19 M20,16 L20,19",
        "storage" => "M5,3 L19,3 L19,21 L5,21 Z M9,6 L15,6 L17,8 L17,12 L15,14 L9,14 L7,12 L7,8 Z M12,10 L12,11 M8,18 L12,18 M16,18 L16.1,18",
        "network" => "M8,3 L16,3 L16,9 L8,9 Z M12,9 L12,14 M5,14 L19,14 M5,14 L5,17 M19,14 L19,17 M2,17 L8,17 L8,21 L2,21 Z M16,17 L22,17 L22,21 L16,21 Z",
        "fan" => "M11,10 C6,6 11,1 15,4 C17,6 15,9 13,11 M14,11 C20,8 24,14 20,17 C18,19 15,16 13,13 M11,14 C11,20 4,21 3,17 C2,14 7,12 10,12 M10,10 L14,10 L14,14 L10,14 Z",
        "battery" => "M4,7 L19,7 L19,17 L4,17 Z M19,10 L22,10 L22,14 L19,14 M8,10 L8,14 M11,10 L11,14 M14,10 L14,14",
        "power" => "M13,2 L5,14 L11,14 L10,22 L19,10 L13,10 Z",
        "temperature" => "M10,14 L10,5 C10,2 14,2 14,5 L14,14 C20,19 13,24 9,20 C7,18 8,16 10,14 M12,8 L12,18 M17,6 L20,6 M17,10 L20,10",
        _ => "M3,18 C1,7 9,1 17,5 C22,8 23,14 21,18 M12,14 L17,9 M6,16 L6.1,16 M6,10 L6.1,10 M12,7 L12.1,7 M18,16 L18.1,16",
    };
}
