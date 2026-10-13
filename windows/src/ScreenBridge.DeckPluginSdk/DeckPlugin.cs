using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenBridge.DeckPluginSdk;

public sealed class DeckPluginRequest
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "keyDown";

    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty;

    [JsonPropertyName("value")]
    public string Value { get; set; } = string.Empty;

    [JsonPropertyName("settings")]
    public Dictionary<string, string> Settings { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

public sealed class DeckPluginState
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("active")]
    public bool Active { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("icon")]
    public string Icon { get; set; } = string.Empty;

    [JsonPropertyName("iconData")]
    public string IconData { get; set; } = string.Empty;

    [JsonPropertyName("color")]
    public string Color { get; set; } = string.Empty;
}

public interface IDeckPlugin
{
    Task<DeckPluginState?> ExecuteAsync(
        DeckPluginRequest request,
        CancellationToken cancellationToken);
}

public static class DeckPluginHost
{
    public static async Task<int> RunAsync(
        IDeckPlugin plugin,
        CancellationToken cancellationToken = default)
    {
        string? line = await Console.In.ReadLineAsync(cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(line))
        {
            return 2;
        }
        DeckPluginRequest? request =
            JsonSerializer.Deserialize<DeckPluginRequest>(line);
        if (request == null
            || !request.Type.Equals("keyDown", StringComparison.Ordinal))
        {
            return 2;
        }
        DeckPluginState? state = await plugin.ExecuteAsync(
                request,
                cancellationToken)
            .ConfigureAwait(false);
        if (state != null)
        {
            await Console.Out.WriteLineAsync(
                    JsonSerializer.Serialize(state))
                .ConfigureAwait(false);
        }
        return 0;
    }
}
