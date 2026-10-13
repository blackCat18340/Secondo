using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

internal static class YeelightMiio
{
    internal static bool Supports(SmartHomeDevice device) =>
        device.Model.StartsWith("yeelink.light.", StringComparison.OrdinalIgnoreCase);

    private static string? Property(SmartHomeCapability capability) =>
        capability.IsColour ? "rgb" : capability.IsColourTemperature ? "ct"
        : capability.PropertyType.Contains(":property:on:", StringComparison.Ordinal) ? "power"
        : capability.PropertyType.Contains(":property:brightness:", StringComparison.Ordinal) ? "bright"
        : capability.PropertyType.Contains(":property:mode:", StringComparison.Ordinal) ? "color_mode"
        : null;

    internal static (string Method, string Parameters)? Command(SmartHomeRequest request)
    {
        string? property = Property(request.Capability);
        if (property == "power" && request.Target is bool on)
            return ("set_power", JsonSerializer.Serialize(new object[] { on ? "on" : "off", "sudden", 0 }));
        if (request.Level is not double level || !double.IsFinite(level)) return null;
        string? method = property switch { "rgb" => "set_rgb", "ct" => "set_ct_abx", "bright" => "set_bright", _ => null };
        return method == null ? null : (method,
            JsonSerializer.Serialize(new object[] { (int)Math.Round(request.Capability.Clamp(level)), "sudden", 0 }));
    }

    internal static async Task<IReadOnlyDictionary<string, string>> ReadAsync(
        SmartHomeDevice device, string token, CancellationToken cancellationToken)
    {
        var capabilities = device.Capabilities.Where(capability => capability.CanRead && Property(capability) != null).ToArray();
        if (capabilities.Length == 0) return new Dictionary<string, string>();
        string? response = await MiioLocal.CallAsync(device.Address, token, "get_prop",
            JsonSerializer.Serialize(capabilities.Select(Property)), cancellationToken).ConfigureAwait(false);
        return Parse(response, capabilities);
    }

    internal static IReadOnlyDictionary<string, string> Parse(string? response, IReadOnlyList<SmartHomeCapability> capabilities)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!MiioLocal.Accepted(response)) return result;
        using var document = JsonDocument.Parse(response!);
        JsonElement values = document.RootElement.GetProperty("result");
        if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() != capabilities.Count) return result;
        for (int index = 0; index < capabilities.Count; index++)
        {
            string value = values[index].ToString();
            if (Property(capabilities[index]) == "power")
            {
                if (value is not ("on" or "off")) continue;
                value = value == "on" ? "true" : "false";
            }
            else if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                || !double.IsFinite(number)) continue;
            result[capabilities[index].Id] = value;
        }
        return result;
    }
}
