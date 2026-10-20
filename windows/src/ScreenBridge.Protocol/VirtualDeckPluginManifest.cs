using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenBridge.Protocol;

// One parser for installation and execution. Older Stream Deck packages identify
// themselves by their .sdPlugin directory rather than a root UUID property.
public sealed class VirtualDeckPluginManifest
{
    public string Id { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Executable { get; set; } = "";
    public string CodePath { get; set; } = "";
    public string CodePathWin { get; set; } = "";
    public string PropertyInspectorPath { get; set; } = "";
    public List<VirtualDeckPluginManifestAction> Actions { get; set; } = [];
    [JsonIgnore] public string Directory { get; set; } = "";
    [JsonIgnore] public bool IsStreamDeck => !string.IsNullOrWhiteSpace(Uuid);
    [JsonIgnore] public string PluginId => IsStreamDeck ? Uuid : Id;
    [JsonIgnore] public string EntryPoint => ((string.IsNullOrWhiteSpace(CodePathWin)
        ? string.IsNullOrWhiteSpace(CodePath) ? Executable : CodePath : CodePathWin) ?? "")
        .Replace("%arch%", Environment.Is64BitProcess ? "x64" : "x86", StringComparison.OrdinalIgnoreCase);

    public static VirtualDeckPluginManifest Parse(string json, string directoryIdentity)
    {
        var manifest = JsonSerializer.Deserialize<VirtualDeckPluginManifest>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Invalid plugin manifest.");
        if (string.IsNullOrWhiteSpace(manifest.Uuid) && string.IsNullOrWhiteSpace(manifest.Id)
            && (!string.IsNullOrWhiteSpace(manifest.CodePath) || !string.IsNullOrWhiteSpace(manifest.CodePathWin))
            && manifest.Actions is { Count: > 0 } && manifest.Actions.All(action => action != null && ValidId(action.Uuid)))
        {
            string name = directoryIdentity.TrimEnd('/', '\\').Replace('\\', '/').Split('/')[^1];
            manifest.Uuid = name.EndsWith(".sdPlugin", StringComparison.OrdinalIgnoreCase) ? name[..^9] : name;
        }
        if (!ValidId(manifest.PluginId) || string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 100
            || string.IsNullOrWhiteSpace(manifest.Version) || manifest.Version.Length > 40
            || string.IsNullOrWhiteSpace(manifest.EntryPoint) || manifest.EntryPoint.Length > 260
            || manifest.Actions is not { Count: > 0 and <= 128 }
            || manifest.Actions.Any(action => action == null || !ValidId(action.ActionId)
                || (manifest.IsStreamDeck && !ValidId(action.Uuid))
                || string.IsNullOrWhiteSpace(action.Name) || action.Name.Length > 100
                || action.States == null || action.States.Count > 128
                || action.States.Any(state => state == null))
            || manifest.Actions.Select(action => action.ActionId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.Actions.Count)
            throw new InvalidDataException("Invalid plugin manifest.");
        foreach (var action in manifest.Actions)
            if (string.IsNullOrWhiteSpace(action.PropertyInspectorPath)) action.PropertyInspectorPath = manifest.PropertyInspectorPath;
        return manifest;
    }

    public static bool ValidId(string? value) => value is { Length: > 0 and <= 100 }
        && value is not ("." or "..") && !value.EndsWith('.')
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_');
}

public sealed class VirtualDeckPluginManifestAction
{
    public string Id { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string PropertyInspectorPath { get; set; } = "";
    public List<VirtualDeckPluginManifestState> States { get; set; } = [];
    [JsonIgnore] public string ActionId => string.IsNullOrWhiteSpace(Uuid) ? Id : Uuid;
}

public sealed class VirtualDeckPluginManifestState
{
    public string Image { get; set; } = "";
    public string Title { get; set; } = "";
}
