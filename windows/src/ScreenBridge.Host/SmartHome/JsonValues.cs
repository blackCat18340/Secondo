using System.Text.Json;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// Reading a string out of a device's reply, whatever it called the field.
/// </summary>
/// <remarks>
/// Every brand spells the same thing differently -- name, deviceName,
/// alias -- so each protocol had grown the same loop over candidate names.
/// Only the copies that were byte-for-byte identical are folded in here.
/// <c>XiaomiAccount</c> keeps its own: it returns the text of any value,
/// so a number reads back as its digits, and folding it in would quietly
/// change what a Xiaomi reply parses to.
/// </remarks>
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
