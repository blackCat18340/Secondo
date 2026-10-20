using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenBridge.App;

internal static class StreamDeckProfileImporter
{
    private const long MaximumEntrySize = 16L * 1024 * 1024;
    private const long MaximumPackageSize = 128L * 1024 * 1024;

    internal static VirtualDeckLayout Import(string path, VirtualDeckStorage? storage = null, bool extract = true)
    {
        storage ??= new();
        if (new FileInfo(path).Length is < 1 or > MaximumPackageSize)
        {
            throw new InvalidDataException("The Stream Deck profile is too large.");
        }
        using FileStream stream = File.OpenRead(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        if (archive.Entries.Count is < 1 or > 2048)
        {
            throw new InvalidDataException("The Stream Deck profile is invalid.");
        }

        ZipArchiveEntry rootEntry = archive.Entries
            .Where(entry => entry.FullName.EndsWith(
                ".sdProfile/manifest.json",
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.FullName.Count(character => character == '/'))
            .FirstOrDefault()
            ?? throw new InvalidDataException(
                "The Stream Deck profile has no root manifest.");
        using JsonDocument rootDocument = ReadJson(rootEntry);
        JsonElement root = rootDocument.RootElement;
        string rootDirectory = rootEntry.FullName[..^"manifest.json".Length];
        string name = Text(root, "Name");
        if (name.Length == 0)
        {
            name = Path.GetFileNameWithoutExtension(path);
        }

        List<ZipArchiveEntry> pageEntries = archive.Entries
            .Where(entry => entry.FullName.StartsWith(
                    rootDirectory + "Profiles/",
                    StringComparison.OrdinalIgnoreCase)
                && entry.FullName.EndsWith(
                    "/manifest.json",
                    StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        bool legacy = TryActions(root, out _);
        if (pageEntries.Count == 0 && !legacy)
        {
            throw new InvalidDataException(
                "The Stream Deck profile contains no keypad pages.");
        }

        string[] pageIds = PageIds(root, Math.Max(1, pageEntries.Count));
        if (pageEntries.Count == pageIds.Length)
        {
            Dictionary<string, ZipArchiveEntry> byFolder = pageEntries
                .ToDictionary(
                    entry => Path.GetFileName(Path.GetDirectoryName(
                        entry.FullName.TrimEnd('/')) ?? string.Empty),
                    StringComparer.OrdinalIgnoreCase);
            List<ZipArchiveEntry> ordered = pageIds
                .Select(id => byFolder.GetValueOrDefault(ProfileFolderId(id)))
                .Where(entry => entry != null)
                .Select(entry => entry!)
                .ToList();
            if (ordered.Count == pageEntries.Count)
            {
                pageEntries = ordered;
            }
        }
        var layout = new VirtualDeckLayout
        {
            Name = name,
            Orientation = "landscape",
        };
        var pages = new List<VirtualDeckPage>();
        if (legacy)
        {
            pages.Add(ParsePage(
                archive,
                root,
                rootDirectory,
                pageIds[0],
                name,
                layout, storage, extract));
        }
        else
        {
            for (int index = 0; index < pageEntries.Count; index++)
            {
                ZipArchiveEntry entry = pageEntries[index];
                using JsonDocument document = ReadJson(entry);
                string directory = entry.FullName[..^"manifest.json".Length];
                pages.Add(ParsePage(
                    archive,
                    document.RootElement,
                    directory,
                    index < pageIds.Length
                        ? pageIds[index]
                        : Guid.NewGuid().ToString("N"),
                    $"Page {index + 1}",
                    layout, storage, extract));
            }
        }

        int columns = pages.SelectMany(page => page.Buttons)
            .Select(button => button.Column + button.ColumnSpan)
            .DefaultIfEmpty(5)
            .Max();
        int rows = pages.SelectMany(page => page.Buttons)
            .Select(button => button.Row + button.RowSpan)
            .DefaultIfEmpty(3)
            .Max();
        // A profile only lists the keys that are used, so the occupied area
        // is a floor, not the deck it came from. Round up to the smallest
        // Stream Deck that holds it rather than importing a sparse profile
        // as a sliver: Mini, Plus and Neo, the standard, then the XL.
        foreach ((int wide, int tall) in new[]
            { (3, 2), (4, 2), (5, 3), (8, 4) })
        {
            if (columns <= wide && rows <= tall)
            {
                columns = wide;
                rows = tall;
                break;
            }
        }
        layout.Columns = Math.Clamp(columns, 1, VirtualDeckLayout.MaximumColumns);
        layout.Rows = Math.Clamp(rows, 1, VirtualDeckLayout.MaximumRows);
        layout.Orientation = layout.Columns >= layout.Rows
            ? "landscape" : "portrait";
        ResolvePageNavigation(pages);
        var profile = new VirtualDeckProfile
        {
            Name = name,
            Pages = pages,
        };
        layout.DefaultProfileId = profile.Id;
        layout.Profiles = [profile];
        layout.Pages = pages;
        return layout;
    }

    private static VirtualDeckPage ParsePage(
        ZipArchive archive,
        JsonElement manifest,
        string directory,
        string id,
        string name,
        VirtualDeckLayout layout, VirtualDeckStorage storage, bool extract)
    {
        var page = new VirtualDeckPage { Id = id, Name = name };
        if (!TryActions(manifest, out JsonElement actions))
        {
            return page;
        }
        foreach (JsonProperty positioned in actions.EnumerateObject())
        {
            string[] coordinate = positioned.Name.Split(',', 2);
            if (coordinate.Length != 2
                || !int.TryParse(coordinate[0], NumberStyles.None,
                    CultureInfo.InvariantCulture, out int column)
                || !int.TryParse(coordinate[1], NumberStyles.None,
                    CultureInfo.InvariantCulture, out int row)
                || column is < 0 or >= VirtualDeckLayout.MaximumColumns
                || row is < 0 or >= VirtualDeckLayout.MaximumRows
                || positioned.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            VirtualDeckButton button = ParseButton(positioned.Value);
            button.Column = column;
            button.Row = row;
            ApplyVisuals(
                archive,
                directory,
                positioned.Name,
                positioned.Value,
                button,
                layout, storage, extract);
            page.Buttons.Add(button);
        }
        return page;
    }

    private static VirtualDeckButton ParseButton(JsonElement source)
    {
        string title = StateText(source, 0, "Title");
        string uuid = Text(source, "UUID").ToLowerInvariant();
        JsonElement settings = Object(source, "Settings");
        var button = new VirtualDeckButton
        {
            Title = title,
            ShowTitle = title.Length > 0 && StateShowsTitle(source, 0),
            Icon = "plugin",
            Action = "none",
            Value = string.Empty,
        };

        if (uuid == "com.elgato.streamdeck.multiactions.routine")
        {
            AddRoutine(button, settings, "Routine", "active");
            bool toggle = AddRoutine(button, settings, "RoutineAlt", "inactive");
            button.Toggle = toggle;
            button.ExecutionMode = toggle
                ? VirtualDeckButton.SwitchMode
                : VirtualDeckButton.SequenceMode;
        }
        else
        {
            button.Actions.Add(ConvertAction(source));
            if (uuid == "com.elgato.streamdeck.system.text"
                && Boolean(settings, "sendEnter"))
            {
                button.Actions.Add(new VirtualDeckAction
                {
                    Type = "hotkey",
                    Value = "ENTER",
                });
            }
        }
        if (button.Actions.Count == 0)
        {
            button.Actions.Add(new VirtualDeckAction { Type = "none" });
        }
        button.Action = button.Actions[0].Type;
        button.Value = button.Actions[0].Value;
        button.Toggle |= StateCount(source) > 1;
        return button;
    }

    private static bool AddRoutine(
        VirtualDeckButton button,
        JsonElement settings,
        string name,
        string condition)
    {
        if (!settings.TryGetProperty(name, out JsonElement routine)
            || routine.ValueKind != JsonValueKind.Array
            || routine.GetArrayLength() == 0)
        {
            return false;
        }
        foreach (JsonElement source in routine.EnumerateArray())
        {
            if (source.ValueKind != JsonValueKind.Object
                || button.Actions.Count >= 32)
            {
                continue;
            }
            VirtualDeckAction action = ConvertAction(source);
            action.Condition = new VirtualDeckCondition { Type = condition };
            button.Actions.Add(action);
            if (Text(source, "UUID").Equals(
                    "com.elgato.streamdeck.system.text",
                    StringComparison.OrdinalIgnoreCase)
                && Boolean(Object(source, "Settings"), "sendEnter")
                && button.Actions.Count < 32)
            {
                button.Actions.Add(new VirtualDeckAction
                {
                    Type = "hotkey",
                    Value = "ENTER",
                    Condition = new VirtualDeckCondition { Type = condition },
                });
            }
        }
        return true;
    }

    private static VirtualDeckAction ConvertAction(JsonElement source)
    {
        string uuid = Text(source, "UUID").ToLowerInvariant();
        JsonElement settings = Object(source, "Settings");
        string path = Text(settings, "path").Trim().Trim('"');
        var action = new VirtualDeckAction();
        switch (uuid)
        {
            case "com.elgato.streamdeck.system.hotkey":
                action.Type = "hotkey";
                action.Value = Hotkey(settings);
                break;
            case "com.elgato.streamdeck.system.open":
                action.Type = "launch";
                action.Value = path;
                action.Settings["targetKind"] = Path.HasExtension(path)
                    ? "application" : "folder";
                break;
            case "com.elgato.streamdeck.system.website":
                action.Type = "url";
                action.Value = path;
                break;
            case "com.elgato.streamdeck.system.text":
                action.Type = "text";
                action.Value = Text(settings, "text");
                break;
            case "com.elgato.streamdeck.system.mute":
                action.Type = "volume";
                action.Value = "mute";
                break;
            case "com.elgato.streamdeck.system.volumeup":
                action.Type = "volume";
                action.Value = "up";
                break;
            case "com.elgato.streamdeck.system.volumedown":
                action.Type = "volume";
                action.Value = "down";
                break;
            case "com.elgato.streamdeck.system.mediaplay":
                action.Type = "media";
                action.Value = "playPause";
                break;
            case "com.elgato.streamdeck.system.medianext":
                action.Type = "media";
                action.Value = "next";
                break;
            case "com.elgato.streamdeck.system.mediaprevious":
                action.Type = "media";
                action.Value = "previous";
                break;
            case "com.elgato.streamdeck.multiactions.delay":
                action.Type = "delay";
                action.Value = Integer(settings, "Delay", 0).ToString(
                    CultureInfo.InvariantCulture);
                break;
            case "com.elgato.streamdeck.profile.backtoparent":
                action.Type = "back";
                break;
            case "com.elgato.streamdeck.page.next":
                action.Type = "page";
                action.Value = "$next";
                break;
            case "com.elgato.streamdeck.page.previous":
                action.Type = "page";
                action.Value = "$previous";
                break;
            default:
                action.Type = "plugin";
                string pluginId = PluginId(uuid);
                action.Value = pluginId + "/" + uuid;
                action.Settings["pluginId"] = pluginId;
                action.Settings["actionId"] = uuid;
                action.Settings["streamDeckSettings"] = settings.GetRawText();
                break;
        }
        return action;
    }

    private static string PluginId(string actionId)
    {
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ScreenBridge",
            "DeckPlugins");
        if (Directory.Exists(root))
        {
            foreach (string manifestPath in Directory.EnumerateFiles(
                root, "manifest.json", SearchOption.AllDirectories))
            {
                try
                {
                    using JsonDocument document = JsonDocument.Parse(
                        File.ReadAllText(manifestPath));
                    JsonElement manifest = document.RootElement;
                    if (manifest.TryGetProperty("Actions", out JsonElement actions)
                        && actions.ValueKind == JsonValueKind.Array
                        && actions.EnumerateArray().Any(candidate =>
                            Text(candidate, "UUID").Equals(
                                actionId,
                                StringComparison.OrdinalIgnoreCase)))
                    {
                        string id = Text(manifest, "UUID");
                        if (id.Length > 0)
                        {
                            return id;
                        }
                    }
                }
                catch (Exception error) when (error is IOException or JsonException)
                {
                }
            }
        }
        int separator = actionId.LastIndexOf('.');
        return separator > 0 ? actionId[..separator] : actionId;
    }

    private static string Hotkey(JsonElement settings)
    {
        if (!settings.TryGetProperty("Hotkeys", out JsonElement hotkeys)
            || hotkeys.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }
        JsonElement key = hotkeys.EnumerateArray().FirstOrDefault(candidate =>
            Integer(candidate, "VKeyCode", -1) is > 0 and <= 0xFE);
        if (key.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }
        var parts = new List<string>();
        if (Boolean(key, "KeyCtrl")) parts.Add("CTRL");
        if (Boolean(key, "KeyShift")) parts.Add("SHIFT");
        if (Boolean(key, "KeyOption")) parts.Add("ALT");
        if (Boolean(key, "KeyCmd")) parts.Add("WIN");
        parts.Add($"VK_{Integer(key, "VKeyCode", 0):X2}");
        return string.Join('+', parts);
    }

    private static void ApplyVisuals(
        ZipArchive archive,
        string pageDirectory,
        string coordinate,
        JsonElement source,
        VirtualDeckButton button,
        VirtualDeckLayout layout, VirtualDeckStorage storage, bool extract)
    {
        string normal = ImportImage(
            archive, pageDirectory, coordinate, StateText(source, 0, "Image"), layout, storage, extract);
        if (normal.Length > 0) button.Icon = normal;
        string active = ImportImage(
            archive, pageDirectory, coordinate, StateText(source, 1, "Image"), layout, storage, extract);
        if (active.Length > 0) button.ActiveIcon = active;
    }

    private static string ImportImage(
        ZipArchive archive,
        string pageDirectory,
        string coordinate,
        string image,
        VirtualDeckLayout layout, VirtualDeckStorage storage, bool extract)
    {
        if (image.Length == 0)
        {
            return string.Empty;
        }
        string file = image.Replace('\\', '/').TrimStart('/');
        string[] candidates =
        [
            pageDirectory + coordinate + "/CustomImages/" + Path.GetFileName(file),
            pageDirectory + coordinate + "/" + file,
            pageDirectory + file,
        ];
        ZipArchiveEntry? entry = candidates.Select(candidate =>
                archive.GetEntry(candidate))
            .FirstOrDefault(candidate => candidate != null);
        if (entry == null || entry.Length is < 1 or > MaximumEntrySize)
        {
            return string.Empty;
        }
        byte[] content;
        using (Stream input = entry.Open())
        using (var output = new MemoryStream())
        {
            input.CopyTo(output);
            content = output.ToArray();
        }
        string hash = Convert.ToHexString(SHA256.HashData(content))
            .ToLowerInvariant();
        VirtualDeckAsset? existing = layout.Assets.FirstOrDefault(asset =>
            asset.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            return VirtualDeckAsset.ReferenceFor(existing.Id);
        }
        string extension = Path.GetExtension(entry.Name).ToLowerInvariant();
        string mime = extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            _ => "image/png",
        };
        string destination = Path.Combine(
            storage.Images,
            hash + (extension.Length is > 1 and <= 5 ? extension : ".png"));
        if (extract && !File.Exists(destination))
        {
            VirtualDeckPackage.WriteAtomic(destination, output => output.Write(content));
        }
        var asset = new VirtualDeckAsset
        {
            Mime = mime,
            Path = destination,
            DisplayName = entry.Name,
            Sha256 = hash,
            Length = content.LongLength,
        };
        layout.Assets.Add(asset);
        return VirtualDeckAsset.ReferenceFor(asset.Id);
    }

    private static void ResolvePageNavigation(IReadOnlyList<VirtualDeckPage> pages)
    {
        for (int index = 0; index < pages.Count; index++)
        {
            foreach (VirtualDeckAction action in pages[index].Buttons
                .SelectMany(button => button.Actions)
                .Where(action => action.Type == "page"))
            {
                action.Value = action.Value switch
                {
                    "$next" => pages[(index + 1) % pages.Count].Id,
                    "$previous" => pages[(index - 1 + pages.Count) % pages.Count].Id,
                    _ => action.Value,
                };
            }
        }
    }

    private static bool TryActions(JsonElement manifest, out JsonElement actions)
    {
        if (manifest.TryGetProperty("Actions", out actions)
            && actions.ValueKind == JsonValueKind.Object)
        {
            return true;
        }
        if (manifest.TryGetProperty("Controllers", out JsonElement controllers)
            && controllers.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement controller in controllers.EnumerateArray())
            {
                if (Text(controller, "Type").Equals(
                        "Keypad",
                        StringComparison.OrdinalIgnoreCase)
                    && controller.TryGetProperty("Actions", out actions)
                    && actions.ValueKind == JsonValueKind.Object)
                {
                    return true;
                }
            }
        }
        actions = default;
        return false;
    }

    private static string[] PageIds(JsonElement root, int count)
    {
        if (root.TryGetProperty("Pages", out JsonElement pages)
            && pages.ValueKind == JsonValueKind.Object
            && pages.TryGetProperty("Pages", out JsonElement ids)
            && ids.ValueKind == JsonValueKind.Array)
        {
            string[] values = ids.EnumerateArray()
                .Select(value => value.GetString() ?? string.Empty)
                .Where(value => value.Length > 0)
                .Take(count)
                .ToArray();
            if (values.Length == count)
            {
                return values;
            }
        }
        return Enumerable.Range(0, count)
            .Select(_ => Guid.NewGuid().ToString("N"))
            .ToArray();
    }

    private static string ProfileFolderId(string uuid)
    {
        string hex = new string(uuid.Where(Uri.IsHexDigit).ToArray()) + "000";
        var result = new System.Text.StringBuilder();
        for (int offset = 0; offset + 5 <= hex.Length; offset += 5)
        {
            if (!int.TryParse(
                    hex.AsSpan(offset, 5),
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture,
                    out int value))
            {
                return string.Empty;
            }
            var encoded = new char[4];
            for (int index = 3; index >= 0; index--)
            {
                int digit = value & 31;
                encoded[index] = digit < 10
                    ? (char)('0' + digit)
                    : (char)('A' + digit - 10);
                value >>= 5;
            }
            result.Append(encoded);
        }
        return result.ToString();
    }

    private static JsonDocument ReadJson(ZipArchiveEntry entry)
    {
        if (entry.Length is < 2 or > 4 * 1024 * 1024)
        {
            throw new InvalidDataException("A Stream Deck manifest is invalid.");
        }
        using Stream input = entry.Open();
        return JsonDocument.Parse(input, new JsonDocumentOptions { MaxDepth = 64 });
    }

    private static JsonElement Object(JsonElement source, string name)
    {
        if (source.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Object)
        {
            return value;
        }
        using JsonDocument empty = JsonDocument.Parse("{}");
        return empty.RootElement.Clone();
    }

    private static int StateCount(JsonElement source) =>
        source.TryGetProperty("States", out JsonElement states)
        && states.ValueKind == JsonValueKind.Array
            ? states.GetArrayLength() : 0;

    private static string StateText(JsonElement source, int index, string name)
    {
        if (!source.TryGetProperty("States", out JsonElement states)
            || states.ValueKind != JsonValueKind.Array
            || index < 0
            || index >= states.GetArrayLength())
        {
            return string.Empty;
        }
        JsonElement state = states[index];
        return Text(state, name);
    }

    private static bool StateShowsTitle(JsonElement source, int index)
    {
        if (!source.TryGetProperty("States", out JsonElement states)
            || states.ValueKind != JsonValueKind.Array
            || index >= states.GetArrayLength())
        {
            return true;
        }
        JsonElement state = states[index];
        if (state.TryGetProperty("ShowTitle", out JsonElement show)
            && show.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return show.GetBoolean();
        }
        return !Text(state, "TitleShow").Equals(
            "hide",
            StringComparison.OrdinalIgnoreCase);
    }

    private static string Text(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object
        && source.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static int Integer(JsonElement source, string name, int fallback) =>
        source.ValueKind == JsonValueKind.Object
        && source.TryGetProperty(name, out JsonElement value)
        && value.TryGetInt32(out int result)
            ? result : fallback;

    private static bool Boolean(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object
        && source.TryGetProperty(name, out JsonElement value)
        && value.ValueKind is JsonValueKind.True or JsonValueKind.False
        && value.GetBoolean();
}
