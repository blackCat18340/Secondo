using System.Text.Json;

namespace Secondo.Host.SmartHome;

internal static class JsonValues
{
    internal static string Text(JsonElement element, params string[] names)
    {
        foreach (string name in names)
        {
            if (element.TryGetProperty(name, out JsonElement value)
                && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString() ?? string.Empty;
            }
        }
        return string.Empty;
    }
}
