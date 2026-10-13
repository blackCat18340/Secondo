using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// Xiaomi devices describe themselves, so the controls are read rather than
/// guessed.
/// </summary>
/// <remarks>
/// Every modern Mi device publishes a machine-readable specification listing its
/// services, its properties and its actions, each with an identifier, a type, a
/// range and a description. There are some forty-seven thousand models in that
/// catalogue. Hand-writing a case for each device class would be endless and
/// wrong the week a new one ships; reading the device's own spec produces the
/// right controls for a pet feeder, a curtain motor or a vacuum without anyone
/// having heard of that model.
///
/// The spec is fetched once per model and cached on disk, so a scan after the
/// first is local.
/// </remarks>
internal static class MiotSpec
{
    private const string Catalogue =
        "https://miot-spec.org/miot-spec-v2/instances?status=all";

    private const string Instance =
        "https://miot-spec.org/miot-spec-v2/instance?type=";

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private static Dictionary<string, string>? _models;

    private static string CacheRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "miot-spec");

    internal static SmartHomeDevice RestoreCachedColorMetadata(SmartHomeDevice device)
    {
        if (!device.Id.StartsWith("miio:", StringComparison.Ordinal)
            || device.Capabilities.All(capability => !capability.Id.StartsWith("miot:", StringComparison.Ordinal)))
            return device;
        string? document = ReadCache(Path.Combine(CacheRoot, Safe(device.Model) + ".json"));
        if (document == null) return device;
        try { return RestoreColorMetadata(device, Parse(document)); }
        catch (JsonException) { return device; }
    }

    internal static SmartHomeDevice RestoreColorMetadata(SmartHomeDevice device,
        IReadOnlyList<SmartHomeCapability> specification)
    {
        var colors = specification
            .ToDictionary(capability => capability.Id, StringComparer.OrdinalIgnoreCase);
        return device with
        {
            Capabilities = device.Capabilities.Select(capability =>
                colors.TryGetValue(capability.Id, out SmartHomeCapability? defined)
                    ? capability with { ColorMode = defined.ColorMode, PropertyType = defined.PropertyType }
                    : capability).ToArray(),
        };
    }

    /// <summary>
    /// Read one model's capabilities, from disk when it has been seen before.
    /// </summary>
    internal static async Task<IReadOnlyList<SmartHomeCapability>> ForModelAsync(
        string model,
        CancellationToken cancellationToken)
    {
        if (model.Length == 0)
        {
            return [];
        }

        string cached = Path.Combine(CacheRoot, Safe(model) + ".json");
        string? document = ReadCache(cached);
        if (document == null)
        {
            string? urn = await UrnForAsync(model, cancellationToken)
                .ConfigureAwait(false);
            if (urn == null)
            {
                return [];
            }
            document = await FetchAsync(Instance + urn, cancellationToken)
                .ConfigureAwait(false);
            if (document == null)
            {
                return [];
            }
            WriteCache(cached, document);
        }
        return Parse(document);
    }

    private static async Task<string?> UrnForAsync(
        string model,
        CancellationToken cancellationToken)
    {
        if (_models == null)
        {
            string index = Path.Combine(CacheRoot, "_index.json");
            string? catalogue = ReadCache(index)
                ?? await FetchAsync(Catalogue, cancellationToken)
                    .ConfigureAwait(false);
            if (catalogue == null)
            {
                return null;
            }
            WriteCache(index, catalogue);
            _models = IndexOf(catalogue);
        }
        return _models.TryGetValue(model, out string? urn) ? urn : null;
    }

    private static Dictionary<string, string> IndexOf(string catalogue)
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using JsonDocument document = JsonDocument.Parse(catalogue);
            JsonElement list = document.RootElement.ValueKind == JsonValueKind.Array
                ? document.RootElement
                : document.RootElement.TryGetProperty(
                        "instances",
                        out JsonElement inner)
                    ? inner
                    : default;
            if (list.ValueKind != JsonValueKind.Array)
            {
                return index;
            }
            foreach (JsonElement entry in list.EnumerateArray())
            {
                string? model = Text(entry, "model");
                string? type = Text(entry, "type");
                if (model != null && type != null)
                {
                    // Several revisions of one model appear; the last wins,
                    // which is the newest published spec.
                    index[model] = type;
                }
            }
        }
        catch (JsonException)
        {
        }
        return index;
    }

    /// <summary>
    /// Turn a spec into the controls a deck can carry.
    /// </summary>
    /// <remarks>
    /// The Device Information service is skipped: a serial number is not a
    /// control. Everything else is taken at the spec's word — a writable boolean
    /// is a toggle, a writable number is a level, a writable enumeration is a set
    /// of choices, an action is a button, and a readable-only property becomes a
    /// value worth showing.
    /// </remarks>
    internal static IReadOnlyList<SmartHomeCapability> Parse(string document)
    {
        var found = new List<SmartHomeCapability>();

        // Which service each control came from, so a name that turns out to be
        // ambiguous can be qualified once the whole spec has been read.
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        JsonElement services;
        try
        {
            using JsonDocument parsed = JsonDocument.Parse(document);
            if (!parsed.RootElement.TryGetProperty("services", out services))
            {
                return found;
            }
            services = services.Clone();
        }
        catch (JsonException)
        {
            return found;
        }

        foreach (JsonElement service in services.EnumerateArray())
        {
            int siid = Number(service, "iid") ?? 0;
            string serviceName = MiotNames.Service(Text(service, "type") ?? string.Empty)
                ?? Text(service, "description") ?? string.Empty;
            if (siid == 0
                || serviceName.Equals(
                    "Device Information",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (service.TryGetProperty("properties", out JsonElement properties)
                && properties.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement property in properties.EnumerateArray())
                {
                    if (Property(siid, serviceName, property)
                        is SmartHomeCapability capability)
                    {
                        owners[capability.Id] = serviceName;
                        found.Add(capability);
                    }
                }
            }

            if (service.TryGetProperty("actions", out JsonElement actions)
                && actions.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement action in actions.EnumerateArray())
                {
                    int aiid = Number(action, "iid") ?? 0;
                    string name = MiotNames.Action(Text(action, "type") ?? string.Empty)
                        ?? Text(action, "description") ?? string.Empty;
                    if (aiid == 0 || name.Length == 0
                        || (action.TryGetProperty("in", out JsonElement inputs)
                            && inputs.ValueKind == JsonValueKind.Array && inputs.GetArrayLength() > 0))
                    {
                        continue;
                    }

                    // An action cannot be undone by pressing it again, and some
                    // of them move a bolt or feed an animal.
                    string actionId = "miot:" + siid + "." + aiid + ".a";
                    owners[actionId] = serviceName;
                    found.Add(new SmartHomeCapability(
                        actionId,
                        Label(serviceName, name),
                        SmartHomeControl.Action)
                    {
                        Consequential = true,
                    });
                }
            }
        }
        return Disambiguate(found, owners);
    }

    private static SmartHomeCapability? Property(
        int siid,
        string serviceName,
        JsonElement property)
    {
        int piid = Number(property, "iid") ?? 0;
        string format = Text(property, "format") ?? string.Empty;
        string type = Text(property, "type") ?? string.Empty;
        string name = MiotNames.Property(type)
            ?? Text(property, "description") ?? string.Empty;
        string colorMode = type.Contains(":property:color:", StringComparison.Ordinal)
            ? "rgb" : type.Contains(":property:color-temperature:", StringComparison.Ordinal)
                ? "temperature" : string.Empty;
        if (piid == 0 || name.Length == 0)
        {
            return null;
        }

        var access = new List<string>();
        if (property.TryGetProperty("access", out JsonElement rights)
            && rights.ValueKind == JsonValueKind.Array)
        {
            access.AddRange(rights.EnumerateArray()
                .Where(entry => entry.ValueKind == JsonValueKind.String)
                .Select(entry => entry.GetString() ?? string.Empty));
        }
        bool writable = access.Contains("write");
        bool readable = access.Contains("read");
        string id = "miot:" + siid + "." + piid;
        string label = Label(serviceName, name);

        if (!writable)
        {
            // Worth showing, not worth a key that does nothing.
            return readable
                ? new SmartHomeCapability(id, label, SmartHomeControl.Reading)
                {
                    CanRead = true,
                    PropertyType = type,
                }
                : null;
        }

        if (format.Equals("bool", StringComparison.OrdinalIgnoreCase))
        {
            return new SmartHomeCapability(id, label, SmartHomeControl.Toggle)
            {
                CanRead = readable,
                PropertyType = type,
            };
        }

        if (property.TryGetProperty("value-list", out JsonElement values)
            && values.ValueKind == JsonValueKind.Array)
        {
            var options = new List<SmartHomeOption>();
            foreach (JsonElement option in values.EnumerateArray())
            {
                int? value = Number(option, "value");
                string? described = Text(option, "description");
                string? text = described == null
                    ? null
                    : MiotNames.Option(described) ?? described;
                if (value.HasValue && !string.IsNullOrWhiteSpace(text))
                {
                    options.Add(new SmartHomeOption(
                        value.Value.ToString(CultureInfo.InvariantCulture),
                        text));
                }
            }
            return options.Count > 0
                ? new SmartHomeCapability(id, label, SmartHomeControl.Choice)
                {
                    Options = options,
                    CanRead = readable,
                    PropertyType = type,
                }
                : null;
        }

        if (property.TryGetProperty("value-range", out JsonElement range)
            && range.ValueKind == JsonValueKind.Array
            && range.GetArrayLength() >= 2)
        {
            double[] bounds = [.. range.EnumerateArray()
                .Where(entry => entry.ValueKind == JsonValueKind.Number)
                .Select(entry => entry.GetDouble())];
            if (bounds.Length >= 2 && bounds[1] > bounds[0])
            {
                return new SmartHomeCapability(id, label, SmartHomeControl.Level)
                {
                    Minimum = bounds[0],
                    Maximum = bounds[1],
                    Step = bounds.Length > 2 && bounds[2] > 0 ? bounds[2] : 1,
                    Unit = colorMode == "rgb"
                        ? null
                        : MiotNames.Unit(Text(property, "unit")),
                    CanRead = readable,
                    ColorMode = colorMode,
                    PropertyType = type,
                };
            }
        }

        // Writable but with no stated shape — a raw string or an unbounded
        // number. A key cannot sensibly drive that, so it is left out rather
        // than shipped as a control that guesses.
        return null;
    }

    /// <summary>
    /// Qualify a name with its service, but only where it would be ambiguous.
    /// </summary>
    /// <remarks>
    /// Specs reuse plain words: a vacuum has a "Status" on three services, and
    /// without the service in front of it a deck shows three identical keys.
    ///
    /// The old rule guessed from the English — four letters or fewer, or a word
    /// on a list of vague ones. Translating the names broke it: Chinese writes
    /// nearly all of them in two characters, so a bulb with one service came out
    /// as 燈光：電源, 燈光：亮度, 燈光：色溫 and so on, the prefix carrying nothing.
    /// It now asks the device instead, and prefixes a name only where that same
    /// name really does appear under more than one service.
    /// </remarks>
    private static string Label(string service, string name) => name;

    /// <summary>
    /// Put the service back in front of the names that need it.
    /// </summary>
    /// <remarks>
    /// Run once the whole spec is parsed, because whether a name is ambiguous
    /// is a fact about the device and not about the property.
    /// </remarks>
    private static List<SmartHomeCapability> Disambiguate(
        List<SmartHomeCapability> found,
        Dictionary<string, string> services)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (SmartHomeCapability capability in found)
        {
            seen[capability.Name] = seen.GetValueOrDefault(capability.Name) + 1;
        }

        for (int index = 0; index < found.Count; index++)
        {
            SmartHomeCapability capability = found[index];
            if (seen[capability.Name] < 2
                || !services.TryGetValue(capability.Id, out string? service)
                || service.Length == 0
                || capability.Name.Contains(service, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            found[index] = capability with
            {
                Name = service + SmartHomeText.Pick("\uff1a", ": ") + capability.Name,
            };
        }
        return found;
    }

    private static async Task<string?> FetchAsync(
        string url,
        CancellationToken cancellationToken)
    {
        try
        {
            return await Client.GetStringAsync(url, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException
            or TaskCanceledException)
        {
            return null;
        }
    }

    private static string? ReadCache(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception error) when (error is IOException
            or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteCache(string path, string content)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        catch (Exception error) when (error is IOException
            or UnauthorizedAccessException)
        {
        }
    }

    private static string Safe(string model) => string.Concat(
        model.Select(character =>
            char.IsLetterOrDigit(character) || character is '.' or '-'
                ? character
                : '_'));

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

    private static int? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int parsed)
                ? parsed
                : null;
}
