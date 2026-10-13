using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ScreenBridge.Protocol;
using System.Globalization;

namespace ScreenBridge.Host.Input;

internal static class VirtualDeckNetworkActions
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    internal static async Task SendHttpAsync(
        VirtualDeckAction action, CancellationToken cancellationToken)
    {
        HttpAction settings = action.Value.TrimStart().StartsWith('{')
            ? JsonSerializer.Deserialize<HttpAction>(action.Value, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("Invalid HTTP action.")
            : new HttpAction { Url = action.Value };
        if (action.Settings.TryGetValue("method", out string? method)) settings.Method = method;
        if (action.Settings.TryGetValue("body", out string? body)) settings.Body = body;
        if (action.Settings.TryGetValue("contentType", out string? contentType)) settings.ContentType = contentType;
        if (action.Settings.TryGetValue("headers", out string? headers) && !string.IsNullOrWhiteSpace(headers))
            settings.Headers = JsonSerializer.Deserialize<Dictionary<string, string>>(headers)
                ?? throw new InvalidDataException("Invalid HTTP headers.");
        await SendHttpAsync(JsonSerializer.Serialize(settings), cancellationToken).ConfigureAwait(false);
    }

    internal static async Task SendHttpAsync(
        string value,
        CancellationToken cancellationToken)
    {
        HttpAction settings = value.TrimStart().StartsWith('{')
            ? JsonSerializer.Deserialize<HttpAction>(
                    value,
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                    })
                ?? throw new InvalidDataException("Invalid HTTP action.")
            : new HttpAction { Url = value };
        if (!Uri.TryCreate(settings.Url, UriKind.Absolute, out Uri? uri)
            || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidDataException("Invalid HTTP action URL.");
        }
        using var request = new HttpRequestMessage(
            new HttpMethod(settings.Method),
            uri);
        if (!string.IsNullOrEmpty(settings.Body))
        {
            request.Content = new StringContent(
                settings.Body,
                Encoding.UTF8,
                settings.ContentType);
        }
        foreach ((string name, string headerValue) in settings.Headers)
        {
            if (!request.Headers.TryAddWithoutValidation(name, headerValue))
            {
                _ = request.Content?.Headers.TryAddWithoutValidation(
                    name,
                    headerValue);
            }
        }
        using HttpResponseMessage response = await Http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    internal static async Task SendObsAsync(
        string value,
        CancellationToken cancellationToken)
    {
        ObsAction settings = JsonSerializer.Deserialize<ObsAction>(
                value,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                })
            ?? throw new InvalidDataException("Invalid OBS action.");
        _ = await SendObsRequestAsync(settings, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task<VirtualDeckState> SendObsAsync(
        VirtualDeckAction action,
        CancellationToken cancellationToken)
    {
        string operation = action.GetSetting("operation", action.Value);
        string url = action.GetSetting("url", "ws://127.0.0.1:4455");
        string password = action.GetSetting("password");
        string scene = action.GetSetting("scene");
        string source = action.GetSetting("source");
        string input = action.GetSetting("input", source);
        string filter = action.GetSetting("filter");
        string target = action.GetSetting("target");
        var state = new VirtualDeckState { Enabled = true };

        async Task<JsonElement> Request(string requestType, object? requestData = null)
        {
            return await SendObsRequestAsync(
                new ObsAction
                {
                    Url = url,
                    Password = password,
                    RequestType = requestType,
                    RequestData = requestData == null
                        ? "{}"
                        : JsonSerializer.Serialize(requestData),
                },
                cancellationToken).ConfigureAwait(false);
        }

        async Task EnsureStudioMode()
        {
            JsonElement current = await Request("GetStudioModeEnabled")
                .ConfigureAwait(false);
            if (!ReadBoolean(current, "studioModeEnabled"))
            {
                _ = await Request(
                    "SetStudioModeEnabled",
                    new { studioModeEnabled = true }).ConfigureAwait(false);
            }
        }

        switch (operation.ToLowerInvariant())
        {
            case "togglestream":
                state.Active = ReadBoolean(
                    await Request("ToggleStream").ConfigureAwait(false),
                    "outputActive");
                break;
            case "togglerecord":
                state.Active = ReadBoolean(
                    await Request("ToggleRecord").ConfigureAwait(false),
                    "outputActive");
                break;
            case "togglerecordpause":
                _ = await Request("ToggleRecordPause").ConfigureAwait(false);
                state.Active = ReadBoolean(
                    await Request("GetRecordStatus").ConfigureAwait(false),
                    "outputPaused");
                break;
            case "togglereplaybuffer":
                state.Active = ReadBoolean(
                    await Request("ToggleReplayBuffer").ConfigureAwait(false),
                    "outputActive");
                break;
            case "savereplay":
                _ = await Request("SaveReplayBuffer").ConfigureAwait(false);
                break;
            case "scene":
                Require(scene, "OBS scene");
                _ = await Request("SetCurrentProgramScene", new { sceneName = scene })
                    .ConfigureAwait(false);
                state.Active = true;
                state.Title = scene;
                break;
            case "previewscene":
                Require(scene, "OBS preview scene");
                await EnsureStudioMode().ConfigureAwait(false);
                _ = await Request("SetCurrentPreviewScene", new { sceneName = scene })
                    .ConfigureAwait(false);
                state.Active = true;
                state.Title = scene;
                break;
            case "scenecollection":
                Require(target, "OBS scene collection");
                _ = await Request(
                    "SetCurrentSceneCollection",
                    new { sceneCollectionName = target }).ConfigureAwait(false);
                state.Active = true;
                state.Title = target;
                break;
            case "sourcevisibility":
            {
                Require(scene, "OBS scene");
                Require(source, "OBS source");
                JsonElement idData = await Request(
                    "GetSceneItemId",
                    new { sceneName = scene, sourceName = source })
                    .ConfigureAwait(false);
                int itemId = idData.GetProperty("sceneItemId").GetInt32();
                JsonElement current = await Request(
                    "GetSceneItemEnabled",
                    new { sceneName = scene, sceneItemId = itemId })
                    .ConfigureAwait(false);
                bool enabled = !ReadBoolean(current, "sceneItemEnabled");
                _ = await Request(
                    "SetSceneItemEnabled",
                    new
                    {
                        sceneName = scene,
                        sceneItemId = itemId,
                        sceneItemEnabled = enabled,
                    }).ConfigureAwait(false);
                state.Active = enabled;
                state.Title = source;
                break;
            }
            case "inputmute":
            {
                Require(input, "OBS audio input");
                JsonElement current = await Request(
                    "GetInputMute",
                    new { inputName = input }).ConfigureAwait(false);
                bool muted = !ReadBoolean(current, "inputMuted");
                _ = await Request(
                    "SetInputMute",
                    new { inputName = input, inputMuted = muted })
                    .ConfigureAwait(false);
                state.Active = muted;
                state.Title = input;
                break;
            }
            case "inputvolume":
            case "inputvolumeup":
            case "inputvolumedown":
            {
                Require(input, "OBS audio input");
                double volume;
                if (operation.Equals("inputvolume", StringComparison.OrdinalIgnoreCase))
                {
                    volume = Number(action, "volume", 100) / 100d;
                }
                else
                {
                    JsonElement current = await Request(
                        "GetInputVolume",
                        new { inputName = input }).ConfigureAwait(false);
                    volume = current.TryGetProperty(
                            "inputVolumeMul",
                            out JsonElement currentVolume)
                        && currentVolume.TryGetDouble(out double parsed)
                            ? parsed
                            : 1;
                    volume += operation.Equals(
                        "inputvolumeup",
                        StringComparison.OrdinalIgnoreCase) ? 0.05 : -0.05;
                }
                volume = Math.Clamp(volume, 0, 2);
                _ = await Request(
                    "SetInputVolume",
                    new { inputName = input, inputVolumeMul = volume })
                    .ConfigureAwait(false);
                state.Active = volume > 0;
                state.Title = input;
                state.Subtitle = $"{volume * 100:0}%";
                break;
            }
            case "media":
            {
                Require(input, "OBS media input");
                string mediaAction = action.GetSetting("mediaAction", "toggle");
                if (mediaAction.Equals("toggle", StringComparison.OrdinalIgnoreCase)
                    || mediaAction.Equals(
                        "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_PLAY_PAUSE",
                        StringComparison.Ordinal))
                {
                    JsonElement mediaStatus = await Request(
                        "GetMediaInputStatus",
                        new { inputName = input }).ConfigureAwait(false);
                    string mediaState = ReadString(mediaStatus, "mediaState");
                    mediaAction = mediaState is "OBS_MEDIA_STATE_PLAYING"
                        or "OBS_MEDIA_STATE_OPENING"
                        or "OBS_MEDIA_STATE_BUFFERING"
                            ? "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_PAUSE"
                            : "OBS_WEBSOCKET_MEDIA_INPUT_ACTION_PLAY";
                }
                _ = await Request(
                    "TriggerMediaInputAction",
                    new
                    {
                        inputName = input,
                        mediaAction,
                    }).ConfigureAwait(false);
                state.Active = IsMediaActive(
                    await Request(
                        "GetMediaInputStatus",
                        new { inputName = input }).ConfigureAwait(false));
                state.Title = input;
                break;
            }
            case "studiomode":
            {
                JsonElement current = await Request("GetStudioModeEnabled")
                    .ConfigureAwait(false);
                bool enabled = !ReadBoolean(current, "studioModeEnabled");
                _ = await Request(
                    "SetStudioModeEnabled",
                    new { studioModeEnabled = enabled }).ConfigureAwait(false);
                state.Active = enabled;
                break;
            }
            case "transition":
                await EnsureStudioMode().ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(target))
                {
                    _ = await Request(
                        "SetCurrentSceneTransition",
                        new { transitionName = target }).ConfigureAwait(false);
                }
                int transitionDuration = checked((int)Math.Clamp(
                    Number(action, "transitionDuration", 300),
                    50,
                    20_000));
                _ = await Request(
                    "SetCurrentSceneTransitionDuration",
                    new { transitionDuration }).ConfigureAwait(false);
                _ = await Request("TriggerStudioModeTransition")
                    .ConfigureAwait(false);
                state.Title = target;
                break;
            case "filter":
            {
                Require(source, "OBS source");
                Require(filter, "OBS source filter");
                JsonElement current = await Request(
                    "GetSourceFilter",
                    new { sourceName = source, filterName = filter })
                    .ConfigureAwait(false);
                bool enabled = !ReadBoolean(current, "filterEnabled");
                _ = await Request(
                    "SetSourceFilterEnabled",
                    new
                    {
                        sourceName = source,
                        filterName = filter,
                        filterEnabled = enabled,
                    }).ConfigureAwait(false);
                state.Active = enabled;
                state.Title = filter;
                break;
            }
            case "screenshot":
            {
                Require(source, "OBS screenshot source");
                string directory = action.GetSetting("directory");
                if (string.IsNullOrWhiteSpace(directory))
                {
                    directory = Path.Combine(
                        Environment.GetFolderPath(
                            Environment.SpecialFolder.MyPictures),
                        "ScreenBridge");
                }
                Directory.CreateDirectory(directory);
                string path = Path.Combine(
                    directory,
                    $"OBS-{DateTime.Now:yyyyMMdd-HHmmss}.png");
                var data = new Dictionary<string, object>
                {
                    ["sourceName"] = source,
                    ["imageFormat"] = "png",
                    ["imageFilePath"] = path,
                };
                _ = await Request("SaveSourceScreenshot", data)
                    .ConfigureAwait(false);
                state.Title = Path.GetFileName(path);
                break;
            }
            case "chaptermarker":
                _ = await Request(
                    "CreateRecordChapter",
                    string.IsNullOrWhiteSpace(target)
                        ? null
                        : new { chapterName = target }).ConfigureAwait(false);
                break;
            case "virtualcamera":
                state.Active = ReadBoolean(
                    await Request("ToggleVirtualCam").ConfigureAwait(false),
                    "outputActive");
                break;
            default:
                throw new InvalidDataException(
                    $"Unsupported OBS action '{operation}'.");
        }
        return state;
    }

    internal static async Task<ObsCatalog> GetObsCatalogAsync(
        string url,
        string password,
        CancellationToken cancellationToken)
    {
        async Task<JsonElement> Request(string requestType, object? data = null)
        {
            return await SendObsRequestAsync(
                new ObsAction
                {
                    Url = url,
                    Password = password,
                    RequestType = requestType,
                    RequestData = data == null ? "{}" : JsonSerializer.Serialize(data),
                },
                cancellationToken).ConfigureAwait(false);
        }

        JsonElement sceneData = await Request("GetSceneList").ConfigureAwait(false);
        JsonElement inputData = await Request("GetInputList").ConfigureAwait(false);
        JsonElement collectionData = await Request("GetSceneCollectionList")
            .ConfigureAwait(false);
        JsonElement transitionData = await Request("GetSceneTransitionList")
            .ConfigureAwait(false);
        string[] scenes = ReadNames(sceneData, "scenes", "sceneName");
        string[] inputs = ReadNames(inputData, "inputs", "inputName");
        string[] collections = ReadStrings(collectionData, "sceneCollections");
        string[] transitions = ReadNames(
            transitionData,
            "transitions",
            "transitionName");
        var sceneSources = new Dictionary<string, string[]>(
            StringComparer.OrdinalIgnoreCase);
        foreach (string scene in scenes)
        {
            JsonElement items = await Request(
                "GetSceneItemList",
                new { sceneName = scene }).ConfigureAwait(false);
            sceneSources[scene] = ReadNames(items, "sceneItems", "sourceName");
        }
        var filters = new Dictionary<string, string[]>(
            StringComparer.OrdinalIgnoreCase);
        string[] filterSources = inputs
            .Concat(scenes)
            .Concat(sceneSources.Values.SelectMany(value => value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (string input in filterSources)
        {
            try
            {
                JsonElement data = await Request(
                    "GetSourceFilterList",
                    new { sourceName = input }).ConfigureAwait(false);
                string[] names = ReadNames(data, "filters", "filterName");
                if (names.Length > 0)
                {
                    filters[input] = names;
                }
            }
            catch (InvalidOperationException)
            {
            }
        }
        return new ObsCatalog(
            scenes,
            inputs,
            collections,
            transitions,
            sceneSources,
            filters);
    }

    internal static async Task<VirtualDeckState?> ReadObsStateAsync(
        VirtualDeckAction action,
        CancellationToken cancellationToken)
    {
        string operation = action.GetSetting("operation", action.Value)
            .ToLowerInvariant();
        string url = action.GetSetting("url", "ws://127.0.0.1:4455");
        string password = action.GetSetting("password");
        string scene = action.GetSetting("scene");
        string source = action.GetSetting("source");
        string input = action.GetSetting("input", source);
        string filter = action.GetSetting("filter");
        string target = action.GetSetting("target");

        async Task<JsonElement> Request(string requestType, object? data = null)
        {
            return await SendObsRequestAsync(
                new ObsAction
                {
                    Url = url,
                    Password = password,
                    RequestType = requestType,
                    RequestData = data == null ? "{}" : JsonSerializer.Serialize(data),
                },
                cancellationToken).ConfigureAwait(false);
        }

        var state = new VirtualDeckState { Enabled = true };
        switch (operation)
        {
            case "togglestream":
                state.Active = ReadBoolean(
                    await Request("GetStreamStatus").ConfigureAwait(false),
                    "outputActive");
                break;
            case "togglerecord":
            case "togglerecordpause":
            {
                JsonElement data = await Request("GetRecordStatus")
                    .ConfigureAwait(false);
                state.Active = ReadBoolean(
                    data,
                    operation == "togglerecord" ? "outputActive" : "outputPaused");
                break;
            }
            case "togglereplaybuffer":
                state.Active = ReadBoolean(
                    await Request("GetReplayBufferStatus").ConfigureAwait(false),
                    "outputActive");
                break;
            case "studiomode":
                state.Active = ReadBoolean(
                    await Request("GetStudioModeEnabled").ConfigureAwait(false),
                    "studioModeEnabled");
                break;
            case "virtualcamera":
                state.Active = ReadBoolean(
                    await Request("GetVirtualCamStatus").ConfigureAwait(false),
                    "outputActive");
                break;
            case "scene":
            {
                JsonElement data = await Request("GetCurrentProgramScene")
                    .ConfigureAwait(false);
                state.Title = ReadString(data, "currentProgramSceneName");
                state.Active = state.Title.Equals(scene, StringComparison.OrdinalIgnoreCase);
                break;
            }
            case "previewscene":
            {
                JsonElement data = await Request("GetCurrentPreviewScene")
                    .ConfigureAwait(false);
                state.Title = ReadString(data, "currentPreviewSceneName");
                state.Active = state.Title.Equals(scene, StringComparison.OrdinalIgnoreCase);
                break;
            }
            case "scenecollection":
            {
                JsonElement data = await Request("GetSceneCollectionList")
                    .ConfigureAwait(false);
                state.Title = ReadString(data, "currentSceneCollectionName");
                state.Active = state.Title.Equals(target, StringComparison.OrdinalIgnoreCase);
                break;
            }
            case "inputmute":
                state.Active = ReadBoolean(
                    await Request("GetInputMute", new { inputName = input })
                        .ConfigureAwait(false),
                    "inputMuted");
                state.Title = input;
                break;
            case "inputvolume":
            case "inputvolumeup":
            case "inputvolumedown":
            {
                JsonElement data = await Request(
                    "GetInputVolume",
                    new { inputName = input }).ConfigureAwait(false);
                double volume = data.TryGetProperty(
                        "inputVolumeMul",
                        out JsonElement current)
                    && current.TryGetDouble(out double parsed)
                        ? parsed
                        : 0;
                state.Active = volume > 0;
                state.Title = input;
                state.Subtitle = $"{volume * 100:0}%";
                break;
            }
            case "sourcevisibility":
            {
                JsonElement id = await Request(
                    "GetSceneItemId",
                    new { sceneName = scene, sourceName = source })
                    .ConfigureAwait(false);
                int itemId = id.GetProperty("sceneItemId").GetInt32();
                state.Active = ReadBoolean(
                    await Request(
                        "GetSceneItemEnabled",
                        new { sceneName = scene, sceneItemId = itemId })
                        .ConfigureAwait(false),
                    "sceneItemEnabled");
                state.Title = source;
                break;
            }
            case "filter":
                state.Active = ReadBoolean(
                    await Request(
                        "GetSourceFilter",
                        new { sourceName = source, filterName = filter })
                        .ConfigureAwait(false),
                    "filterEnabled");
                state.Title = filter;
                break;
            case "media":
                Require(input, "OBS media input");
                state.Active = IsMediaActive(
                    await Request(
                        "GetMediaInputStatus",
                        new { inputName = input }).ConfigureAwait(false));
                state.Title = input;
                break;
            default:
                return null;
        }
        return state;
    }

    private static async Task<JsonElement> SendObsRequestAsync(
        ObsAction settings,
        CancellationToken cancellationToken)
    {
        ObsConnectionSettings connection = ResolveObsConnectionSettings(
            settings.Url,
            settings.Password);
        settings.Url = connection.Url;
        settings.Password = connection.Password;
        if (!Uri.TryCreate(settings.Url, UriKind.Absolute, out Uri? uri)
            || uri.Scheme is not ("ws" or "wss")
            || string.IsNullOrWhiteSpace(settings.RequestType))
        {
            throw new InvalidDataException("Invalid OBS action settings.");
        }
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(uri, cancellationToken)
            .ConfigureAwait(false);
        using JsonDocument hello = await ReceiveAsync(
                socket,
                cancellationToken)
            .ConfigureAwait(false);
        JsonElement helloData = hello.RootElement.GetProperty("d");
        string authentication = string.Empty;
        if (helloData.TryGetProperty(
                "authentication",
                out JsonElement authData))
        {
            string salt = authData.GetProperty("salt").GetString()
                ?? string.Empty;
            string challenge = authData.GetProperty("challenge").GetString()
                ?? string.Empty;
            authentication = ObsAuthentication(
                settings.Password,
                salt,
                challenge);
        }
        var identify = new Dictionary<string, object>
        {
            ["rpcVersion"] = 1,
        };
        if (authentication.Length > 0)
        {
            identify["authentication"] = authentication;
        }
        await SendAsync(
                socket,
                new { op = 1, d = identify },
                cancellationToken)
            .ConfigureAwait(false);
        using JsonDocument identified = await ReceiveAsync(
                socket,
                cancellationToken)
            .ConfigureAwait(false);
        if (identified.RootElement.GetProperty("op").GetInt32() != 2)
        {
            throw new InvalidOperationException(
                "OBS WebSocket authentication failed.");
        }
        string requestId = Guid.NewGuid().ToString("N");
        object requestData = string.IsNullOrWhiteSpace(settings.RequestData)
            ? new { }
            : JsonSerializer.Deserialize<JsonElement>(settings.RequestData);
        await SendAsync(
                socket,
                new
                {
                    op = 6,
                    d = new
                    {
                        requestType = settings.RequestType,
                        requestId,
                        requestData,
                    },
                },
                cancellationToken)
            .ConfigureAwait(false);
        JsonElement responseData;
        while (true)
        {
            using JsonDocument response = await ReceiveAsync(
                    socket,
                    cancellationToken)
                .ConfigureAwait(false);
            JsonElement root = response.RootElement;
            if (!root.TryGetProperty("op", out JsonElement opcode)
                || opcode.GetInt32() != 7
                || !root.TryGetProperty("d", out JsonElement candidate)
                || !candidate.TryGetProperty(
                    "requestId",
                    out JsonElement responseId)
                || !string.Equals(
                    responseId.GetString(),
                    requestId,
                    StringComparison.Ordinal))
            {
                continue;
            }
            responseData = candidate.Clone();
            break;
        }
        JsonElement status = responseData.GetProperty("requestStatus");
        if (!status.GetProperty("result").GetBoolean())
        {
            string comment = status.TryGetProperty(
                    "comment",
                    out JsonElement commentElement)
                ? commentElement.GetString() ?? "OBS request failed."
                : "OBS request failed.";
            throw new InvalidOperationException(comment);
        }
        JsonElement result = responseData.TryGetProperty(
                "responseData",
                out JsonElement resultData)
            ? resultData.Clone()
            : JsonSerializer.SerializeToElement(new { });
        await socket.CloseOutputAsync(
                WebSocketCloseStatus.NormalClosure,
                string.Empty,
                cancellationToken)
            .ConfigureAwait(false);
        return result;
    }

    internal static ObsConnectionSettings ResolveObsConnectionSettings(
        string url,
        string password)
    {
        string resolvedUrl = string.IsNullOrWhiteSpace(url)
            ? "ws://127.0.0.1:4455"
            : url.Trim();
        if (!Uri.TryCreate(resolvedUrl, UriKind.Absolute, out Uri? uri)
            || !uri.IsLoopback)
        {
            return new ObsConnectionSettings(
                resolvedUrl,
                password,
                false,
                null);
        }
        if (uri.Port != 4455)
        {
            return new ObsConnectionSettings(
                resolvedUrl,
                password,
                true,
                null);
        }

        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "obs-studio",
            "plugin_config",
            "obs-websocket",
            "config.json");
        if (!File.Exists(path))
        {
            return new ObsConnectionSettings(
                resolvedUrl,
                password,
                true,
                null);
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                File.ReadAllText(path));
            JsonElement root = document.RootElement;
            int port = root.TryGetProperty("server_port", out JsonElement portValue)
                && portValue.TryGetInt32(out int configuredPort)
                && configuredPort is > 0 and <= ushort.MaxValue
                    ? configuredPort
                    : 4455;
            bool? serverEnabled = root.TryGetProperty(
                    "server_enabled",
                    out JsonElement enabledValue)
                && enabledValue.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? enabledValue.GetBoolean()
                    : null;
            bool authenticationRequired = root.TryGetProperty(
                    "auth_required",
                    out JsonElement authValue)
                && authValue.ValueKind == JsonValueKind.True;
            string configuredPassword = root.TryGetProperty(
                    "server_password",
                    out JsonElement passwordValue)
                ? passwordValue.GetString() ?? string.Empty
                : string.Empty;
            return new ObsConnectionSettings(
                $"ws://127.0.0.1:{port}",
                authenticationRequired ? configuredPassword : string.Empty,
                true,
                serverEnabled);
        }
        catch (JsonException)
        {
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return new ObsConnectionSettings(
            resolvedUrl,
            password,
            true,
            null);
    }

    private static double Number(
        VirtualDeckAction action,
        string key,
        double fallback) =>
        double.TryParse(
            action.GetSetting(key),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double value)
                ? value
                : fallback;

    private static bool ReadBoolean(JsonElement value, string name) =>
        value.TryGetProperty(name, out JsonElement property)
        && property.ValueKind is JsonValueKind.True or JsonValueKind.False
        && property.GetBoolean();

    private static bool IsMediaActive(JsonElement value) =>
        ReadString(value, "mediaState") is "OBS_MEDIA_STATE_PLAYING"
            or "OBS_MEDIA_STATE_OPENING"
            or "OBS_MEDIA_STATE_BUFFERING";

    private static string ReadString(JsonElement value, string name) =>
        value.TryGetProperty(name, out JsonElement property)
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static void Require(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"Select a {name} first.");
        }
    }

    private static string[] ReadNames(
        JsonElement data,
        string arrayName,
        string propertyName)
    {
        if (!data.TryGetProperty(arrayName, out JsonElement values)
            || values.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return values.EnumerateArray()
            .Select(value => value.TryGetProperty(propertyName, out JsonElement name)
                ? name.GetString() ?? string.Empty
                : string.Empty)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string[] ReadStrings(JsonElement data, string arrayName)
    {
        if (!data.TryGetProperty(arrayName, out JsonElement values)
            || values.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return values.EnumerateArray()
            .Select(value => value.GetString() ?? string.Empty)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string ObsAuthentication(
        string password,
        string salt,
        string challenge)
    {
        string secret = Convert.ToBase64String(SHA256.HashData(
            Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(SHA256.HashData(
            Encoding.UTF8.GetBytes(secret + challenge)));
    }

    private static async Task SendAsync(
        ClientWebSocket socket,
        object value,
        CancellationToken cancellationToken)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value);
        await socket.SendAsync(
                data,
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<JsonDocument> ReceiveAsync(
        ClientWebSocket socket,
        CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        while (true)
        {
            WebSocketReceiveResult result = await socket.ReceiveAsync(
                    buffer,
                    cancellationToken)
                .ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new IOException("The WebSocket connection closed.");
            }
            output.Write(buffer, 0, result.Count);
            if (output.Length > 1024 * 1024)
            {
                throw new InvalidDataException(
                    "The WebSocket response was too large.");
            }
            if (result.EndOfMessage)
            {
                return JsonDocument.Parse(output.ToArray());
            }
        }
    }

    private sealed class HttpAction
    {
        public string Url { get; set; } = string.Empty;
        public string Method { get; set; } = "POST";
        public string Body { get; set; } = string.Empty;
        public string ContentType { get; set; } = "application/json";
        public Dictionary<string, string> Headers { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class ObsAction
    {
        public string Url { get; set; } = "ws://127.0.0.1:4455";
        public string Password { get; set; } = string.Empty;
        public string RequestType { get; set; } = string.Empty;
        public string RequestData { get; set; } = string.Empty;
    }

    internal sealed record ObsConnectionSettings(
        string Url,
        string Password,
        bool IsLocal,
        bool? LocalServerEnabled);

    internal sealed record ObsCatalog(
        string[] Scenes,
        string[] Inputs,
        string[] SceneCollections,
        string[] Transitions,
        IReadOnlyDictionary<string, string[]> SceneSources,
        IReadOnlyDictionary<string, string[]> Filters);
}
