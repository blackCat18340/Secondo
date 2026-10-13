using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ScreenBridge.Windows.Diagnostics;
using ScreenBridge.Protocol;
using System.Diagnostics;

namespace ScreenBridge.Host.Input;

internal sealed record StreamDeckPropertyInspectorInfo(
    string HtmlPath,
    int Port,
    string Uuid,
    string RegistrationEvent,
    string RegistrationInfo,
    string ActionInfo);

internal sealed record StreamDeckPluginContext(
    string DeviceId,
    string DeviceName,
    int Columns,
    int Rows,
    int Column,
    int Row,
    bool IsInMultiAction)
{
    internal static StreamDeckPluginContext Default { get; } = new(
        "screenbridge",
        "ScreenBridge Virtual Deck",
        3,
        2,
        0,
        0,
        false);

    internal static StreamDeckPluginContext Create(
        string deviceId,
        string deviceName,
        VirtualDeckLayout layout,
        VirtualDeckButton button)
    {
        int columns = Math.Clamp(
            layout.Columns,
            1,
            VirtualDeckLayout.MaximumColumns);
        int rows = Math.Clamp(
            layout.Rows,
            1,
            VirtualDeckLayout.MaximumRows);
        return new StreamDeckPluginContext(
            string.IsNullOrWhiteSpace(deviceId) ? "screenbridge" : deviceId,
            string.IsNullOrWhiteSpace(deviceName)
                ? "ScreenBridge Virtual Deck"
                : deviceName,
            columns,
            rows,
            Math.Clamp(button.Column, 0, columns - 1),
            Math.Clamp(button.Row, 0, rows - 1),
            button.Actions.Count > 1);
    }
}

internal static class StreamDeckPluginRuntime
{
    private static readonly ConcurrentDictionary<string, PluginHost> Hosts =
        new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsStreamDeckPlugin(string pluginId)
    {
        return TryReadManifest(pluginId, out _);
    }

    internal static async Task<StreamDeckPropertyInspectorInfo> PropertyInspectorAsync(
        string buttonId,
        VirtualDeckAction action,
        StreamDeckPluginContext pluginContext,
        CancellationToken cancellationToken)
    {
        (string pluginId, string actionId) = PluginSelection(action);
        PluginManifest manifest = ReadManifest(pluginId);
        PluginAction pluginAction = manifest.Actions.FirstOrDefault(item =>
                item.Uuid.Equals(actionId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(
                "The selected Stream Deck plugin action does not exist.");
        if (string.IsNullOrWhiteSpace(pluginAction.PropertyInspectorPath))
        {
            throw new InvalidOperationException(
                "This Stream Deck action has no property inspector.");
        }
        PluginHost host = Host(pluginId, manifest, pluginContext);
        string context = "screenbridge-" + buttonId;
        action.Settings["screenBridgeContext"] = context;
        await host.RegisterAsync(
            context,
            actionId,
            action,
            pluginContext,
            _ => Task.CompletedTask,
            cancellationToken).ConfigureAwait(false);
        return await host.PropertyInspectorAsync(
            context,
            actionId,
            action,
            pluginContext,
            pluginAction.PropertyInspectorPath,
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<VirtualDeckState?> PressAsync(
        VirtualDeckAction action,
        StreamDeckPluginContext pluginContext,
        CancellationToken cancellationToken)
    {
        (string pluginId, string actionId) = PluginSelection(action);
        PluginManifest manifest = ReadManifest(pluginId);
        if (!manifest.Actions.Any(item => item.Uuid.Equals(
                actionId,
                StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException(
                "The selected Stream Deck plugin action does not exist.");
        }
        PluginHost host = Host(pluginId, manifest, pluginContext);
        string context = action.GetSetting("screenBridgeContext");
        if (context.Length == 0)
        {
            context = "screenbridge-" + Guid.NewGuid().ToString("N");
            action.Settings["screenBridgeContext"] = context;
            await host.RegisterAsync(
                context,
                actionId,
                action,
                pluginContext,
                _ => Task.CompletedTask,
                cancellationToken).ConfigureAwait(false);
        }
        await host.PressAsync(context, actionId, action, cancellationToken)
            .ConfigureAwait(false);
        return host.State(context);
    }

    internal static async Task ObserveAsync(
        IEnumerable<(
            string ButtonId,
            VirtualDeckAction Action,
            StreamDeckPluginContext Context)> registrations,
        Func<VirtualDeckState, Task> onState,
        CancellationToken cancellationToken)
    {
        var active = new List<(PluginHost Host, string Context)>();
        try
        {
            foreach ((
                string buttonId,
                VirtualDeckAction action,
                StreamDeckPluginContext pluginContext) in registrations)
            {
                (string pluginId, string actionId) = PluginSelection(action);
                if (!TryReadManifest(pluginId, out PluginManifest? manifest))
                {
                    continue;
                }
                if (!manifest!.Actions.Any(item => item.Uuid.Equals(
                        actionId,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                PluginHost host = Host(pluginId, manifest!, pluginContext);
                string context = $"screenbridge-{buttonId}";
                action.Settings["screenBridgeContext"] = context;
                await host.RegisterAsync(
                    context,
                    actionId,
                    action,
                    pluginContext,
                    async state =>
                    {
                        state.ButtonId = buttonId;
                        await onState(state).ConfigureAwait(false);
                    },
                    cancellationToken).ConfigureAwait(false);
                active.Add((host, context));
            }
            await Task.Delay(Timeout.Infinite, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            foreach ((PluginHost host, string context) in active)
            {
                await host.UnregisterAsync(context).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Ends every running plugin: tells it the deck has gone, closes the
    /// socket and stops the process. Without this the plugin processes
    /// outlived the session that started them.
    /// </summary>
    internal static async Task ShutdownAsync()
    {
        foreach (KeyValuePair<string, PluginHost> pair in Hosts.ToArray())
        {
            if (Hosts.TryRemove(pair.Key, out PluginHost? host))
            {
                await host.StopAsync().ConfigureAwait(false);
            }
        }
    }

    private static PluginHost Host(
        string pluginId,
        PluginManifest manifest,
        StreamDeckPluginContext context)
    {
        string key = string.Join(
            "|",
            pluginId,
            context.DeviceId,
            context.DeviceName,
            context.Columns,
            context.Rows);
        return Hosts.GetOrAdd(key, _ => new PluginHost(manifest, context));
    }

    private static (string PluginId, string ActionId) PluginSelection(
        VirtualDeckAction action)
    {
        string pluginId = action.GetSetting("pluginId");
        string actionId = action.GetSetting("actionId");
        string[] parts = action.Value.Split(
            '/',
            2,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (pluginId.Length == 0 && parts.Length == 2)
        {
            pluginId = parts[0];
            actionId = parts[1];
        }
        if (!ValidId(pluginId) || !ValidId(actionId))
        {
            throw new InvalidOperationException(
                "The Stream Deck plugin action is incomplete.");
        }
        return (pluginId, actionId);
    }

    private static readonly string PluginRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "DeckPlugins");

    private static PluginManifest ReadManifest(string pluginId)
    {
        if (TryReadManifest(pluginId, out PluginManifest? manifest)
            && manifest != null)
        {
            return manifest;
        }
        throw new InvalidDataException(
            "The selected plugin is not a compatible Stream Deck plugin.");
    }

    private static bool TryReadManifest(
        string pluginId,
        out PluginManifest? manifest)
    {
        manifest = null;
        if (!ValidId(pluginId))
        {
            return false;
        }
        string root = Path.GetFullPath(PluginRoot)
            + Path.DirectorySeparatorChar;
        string directory = Path.GetFullPath(Path.Combine(PluginRoot, pluginId));
        if (!directory.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string path = Path.Combine(directory, "manifest.json");
        if (!File.Exists(path))
        {
            return false;
        }
        try
        {
            PluginManifest? parsed = JsonSerializer.Deserialize<PluginManifest>(
                File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (parsed == null
                || !parsed.Uuid.Equals(pluginId, StringComparison.OrdinalIgnoreCase)
                || parsed.Actions.Count == 0
                || string.IsNullOrWhiteSpace(parsed.Executable))
            {
                return false;
            }
            parsed.Directory = directory;
            manifest = parsed;
            return true;
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
            DiagnosticLog.Warning("StreamDeckPluginManifestInvalid", error.Message);
            return false;
        }
    }

    private static bool ValidId(string value) =>
        value.Length is > 0 and <= 160
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '.' or '-' or '_');

    private sealed class PluginHost
    {
        private readonly PluginManifest _manifest;
        private readonly StreamDeckPluginContext _device;
        private readonly SemaphoreSlim _startLock = new(1, 1);
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly SemaphoreSlim _inspectorSendLock = new(1, 1);
        private readonly Dictionary<string, Registration> _registrations =
            new(StringComparer.Ordinal);
        private readonly Dictionary<string, VirtualDeckState> _states =
            new(StringComparer.Ordinal);
        private readonly CancellationTokenSource _lifetime = new();
        private HttpListener? _listener;
        private Process? _process;
        private WebSocket? _socket;
        private readonly ConcurrentDictionary<string, WebSocket> _inspectors =
            new(StringComparer.Ordinal);
        private int _port;
        private JsonElement _globalSettings;

        internal PluginHost(
            PluginManifest manifest,
            StreamDeckPluginContext device)
        {
            _manifest = manifest;
            _device = device;
            _globalSettings = LoadJson(SettingsPath("global"));
        }

        /// <summary>
        /// The other half of deviceDidConnect. A plugin that is told the
        /// deck went away can put its own state down; one that is killed
        /// mid-sentence cannot.
        /// </summary>
        internal async Task StopAsync()
        {
            try
            {
                if (_socket is { State: WebSocketState.Open })
                {
                    await SendAsync(
                            new
                            {
                                @event = "deviceDidDisconnect",
                                device = _device.DeviceId,
                            },
                            CancellationToken.None)
                        .ConfigureAwait(false);
                    await _socket.CloseAsync(
                            WebSocketCloseStatus.NormalClosure,
                            "deck closed",
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is WebSocketException
                or ObjectDisposedException or OperationCanceledException
                or IOException)
            {
                // It was already gone; nothing to say goodbye to.
            }

            _lifetime.Cancel();
            try
            {
                _listener?.Stop();
            }
            catch (Exception error) when (
                error is ObjectDisposedException or HttpListenerException)
            {
                // Already stopped.
            }
            try
            {
                if (_process is { HasExited: false })
                {
                    // Give it a moment to leave on its own before insisting.
                    if (!_process.WaitForExit(1500))
                    {
                        _process.Kill(entireProcessTree: true);
                    }
                }
            }
            catch (Exception error) when (error is InvalidOperationException
                or System.ComponentModel.Win32Exception
                or NotSupportedException)
            {
                // It had already ended.
            }
            _process?.Dispose();
            _process = null;
            _socket?.Dispose();
            _socket = null;
        }

        internal VirtualDeckState? State(string context)
        {
            lock (_states)
            {
                return _states.TryGetValue(context, out VirtualDeckState? state)
                    ? Clone(state) : null;
            }
        }

        internal async Task RegisterAsync(
            string context,
            string actionId,
            VirtualDeckAction action,
            StreamDeckPluginContext pluginContext,
            Func<VirtualDeckState, Task> onState,
            CancellationToken cancellationToken)
        {
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
            if (!action.Settings.ContainsKey("streamDeckSettings"))
            {
                JsonElement saved = LoadJson(SettingsPath(context));
                action.Settings["streamDeckSettings"] = saved.GetRawText();
            }
            lock (_registrations)
            {
                _registrations[context] = new Registration(
                    actionId,
                    action,
                    pluginContext,
                    onState);
            }
            await SendAsync(new
            {
                action = actionId,
                @event = "willAppear",
                context,
                device = pluginContext.DeviceId,
                payload = Payload(action, pluginContext),
            }, cancellationToken).ConfigureAwait(false);
            await SendSettingsAsync(
                    context,
                    actionId,
                    action,
                    pluginContext,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        internal async Task UnregisterAsync(string context)
        {
            Registration? registration;
            lock (_registrations)
            {
                _registrations.Remove(context, out registration);
            }
            if (registration == null || _socket?.State != WebSocketState.Open)
            {
                return;
            }
            try
            {
                await SendAsync(new
                {
                    action = registration.ActionId,
                    @event = "willDisappear",
                    context,
                    device = registration.Context.DeviceId,
                    payload = Payload(
                        registration.Action,
                        registration.Context),
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or WebSocketException)
            {
                DiagnosticLog.Debug("StreamDeckPluginDisconnected", error.Message);
            }
        }

        internal async Task PressAsync(
            string context,
            string actionId,
            VirtualDeckAction action,
            CancellationToken cancellationToken)
        {
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
            Registration? registration;
            lock (_registrations)
            {
                _registrations.TryGetValue(context, out registration);
            }
            StreamDeckPluginContext pluginContext = registration?.Context
                ?? _device;
            object payload = Payload(action, pluginContext);
            await SendAsync(new
            {
                action = actionId,
                @event = "keyDown",
                context,
                device = pluginContext.DeviceId,
                payload,
            }, cancellationToken).ConfigureAwait(false);
            await Task.Delay(35, cancellationToken).ConfigureAwait(false);
            await SendAsync(new
            {
                action = actionId,
                @event = "keyUp",
                context,
                device = pluginContext.DeviceId,
                payload,
            }, cancellationToken).ConfigureAwait(false);
        }

        internal async Task<StreamDeckPropertyInspectorInfo> PropertyInspectorAsync(
            string context,
            string actionId,
            VirtualDeckAction action,
            StreamDeckPluginContext pluginContext,
            string relativePath,
            CancellationToken cancellationToken)
        {
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
            string root = Path.GetFullPath(_manifest.Directory)
                + Path.DirectorySeparatorChar;
            string path = Path.GetFullPath(Path.Combine(_manifest.Directory, relativePath));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(path)
                || !Path.GetExtension(path).Equals(".html", StringComparison.OrdinalIgnoreCase))
            {
                throw new FileNotFoundException(
                    "The Stream Deck property inspector is missing.",
                    path);
            }
            string info = RegistrationInfo();
            string actionInfo = JsonSerializer.Serialize(new
            {
                action = actionId,
                context,
                device = pluginContext.DeviceId,
                payload = Payload(action, pluginContext),
            });
            return new StreamDeckPropertyInspectorInfo(
                path,
                _port,
                context,
                "registerPropertyInspector",
                info,
                actionInfo);
        }

        private async Task EnsureStartedAsync(CancellationToken cancellationToken)
        {
            if (_socket?.State == WebSocketState.Open)
            {
                return;
            }
            await _startLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_socket?.State == WebSocketState.Open)
                {
                    return;
                }
                int port = FreePort();
                _port = port;
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                _listener.Start();
                _process = StartPlugin(port);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken,
                    _lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                HttpListenerContext request = await _listener.GetContextAsync()
                    .WaitAsync(timeout.Token).ConfigureAwait(false);
                if (!request.Request.IsWebSocketRequest)
                {
                    request.Response.StatusCode = 400;
                    request.Response.Close();
                    throw new InvalidDataException(
                        "The Stream Deck plugin did not open a WebSocket connection.");
                }
                HttpListenerWebSocketContext accepted =
                    await request.AcceptWebSocketAsync(null).ConfigureAwait(false);
                _socket = accepted.WebSocket;
                // Both run for the life of the plugin and are never waited
                // on; the cancellation source is what stops them.
                _ = ReceiveAsync(_lifetime.Token);
                _ = AcceptInspectorsAsync(_lifetime.Token);
                await SendAsync(new
                {
                    @event = "deviceDidConnect",
                    device = _device.DeviceId,
                    deviceInfo = new
                    {
                        name = _device.DeviceName,
                        size = new
                        {
                            columns = _device.Columns,
                            rows = _device.Rows,
                        },
                        type = 0,
                    },
                }, cancellationToken).ConfigureAwait(false);
                DiagnosticLog.Info(
                    "StreamDeckPluginStarted",
                    $"Started Stream Deck plugin '{_manifest.Name}'.");
            }
            finally
            {
                _startLock.Release();
            }
        }

        private Process StartPlugin(int port)
        {
            string codePath = _manifest.Executable.Replace(
                "%arch%",
                Environment.Is64BitProcess ? "x64" : "x86",
                StringComparison.OrdinalIgnoreCase);
            string target = Path.GetFullPath(Path.Combine(_manifest.Directory, codePath));
            string directoryPrefix = Path.GetFullPath(_manifest.Directory)
                + Path.DirectorySeparatorChar;
            if (!target.StartsWith(directoryPrefix, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(target))
            {
                throw new FileNotFoundException(
                    "The Stream Deck plugin executable is missing.",
                    target);
            }
            var start = new ProcessStartInfo
            {
                FileName = target,
                WorkingDirectory = _manifest.Directory,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (Path.GetExtension(target).Equals(".js", StringComparison.OrdinalIgnoreCase))
            {
                start.FileName = ResolveNode(_manifest.Directory);
                start.ArgumentList.Add(target);
            }
            start.ArgumentList.Add("-port");
            start.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("-pluginUUID");
            start.ArgumentList.Add(_manifest.Uuid);
            start.ArgumentList.Add("-registerEvent");
            start.ArgumentList.Add("registerPlugin");
            start.ArgumentList.Add("-info");
            start.ArgumentList.Add(RegistrationInfo());
            return Process.Start(start)
                ?? throw new InvalidOperationException(
                    "The Stream Deck plugin process did not start.");
        }

        private string RegistrationInfo()
        {
            return JsonSerializer.Serialize(new
            {
                application = new
                {
                    font = "Segoe UI",
                    language = "en",
                    platform = "windows",
                    platformVersion = Environment.OSVersion.VersionString,
                    version = ScreenBridgeVersion.Current,
                },
                plugin = new { uuid = _manifest.Uuid, version = _manifest.Version },
                devicePixelRatio = 1,
                devices = new[]
                {
                    new
                    {
                        id = _device.DeviceId,
                        name = _device.DeviceName,
                        size = new
                        {
                            columns = _device.Columns,
                            rows = _device.Rows,
                        },
                        type = 0,
                    },
                },
            });
        }

        /// <summary>
        /// Where Node is. A plugin may carry its own, ScreenBridge may have
        /// been given one, or the machine may have it installed. Saying
        /// "requires the bundled runtime" when there is no bundled runtime
        /// tells nobody what to do.
        /// </summary>
        private static string ResolveNode(string pluginDirectory)
        {
            string[] candidates =
            [
                Path.Combine(pluginDirectory, "node.exe"),
                Path.Combine(pluginDirectory, "node", "node.exe"),
                Path.Combine(AppContext.BaseDirectory, "node", "node.exe"),
            ];
            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            foreach (string directory in (
                Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                    .Split(Path.PathSeparator,
                        StringSplitOptions.RemoveEmptyEntries
                            | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.Combine(directory, "node.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // A malformed PATH entry is not worth failing over.
                }
            }
            throw new FileNotFoundException(
                "This plugin is written in JavaScript and needs Node to run. "
                + "Install Node.js, or put node.exe in the plugin's own "
                + "folder. Plugins written in C# or C++ need nothing extra.");
        }

        private async Task AcceptInspectorsAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested
                    && _listener?.IsListening == true)
                {
                    HttpListenerContext request = await _listener.GetContextAsync()
                        .WaitAsync(cancellationToken).ConfigureAwait(false);
                    if (!request.Request.IsWebSocketRequest)
                    {
                        request.Response.StatusCode = 400;
                        request.Response.Close();
                        continue;
                    }
                    HttpListenerWebSocketContext accepted =
                        await request.AcceptWebSocketAsync(null).ConfigureAwait(false);
                    _ = ReceiveInspectorAsync(
                        accepted.WebSocket,
                        cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception error) when (error is HttpListenerException
                or WebSocketException or ObjectDisposedException)
            {
                DiagnosticLog.Debug("PropertyInspectorListenerStopped", error.Message);
            }
        }

        private async Task ReceiveInspectorAsync(
            WebSocket socket,
            CancellationToken cancellationToken)
        {
            string context = string.Empty;
            byte[] buffer = new byte[1024 * 1024];
            try
            {
                while (socket.State == WebSocketState.Open
                    && !cancellationToken.IsCancellationRequested)
                {
                    int length = 0;
                    ValueWebSocketReceiveResult result;
                    do
                    {
                        if (length == buffer.Length)
                        {
                            throw new InvalidDataException(
                                "Property inspector message is too large.");
                        }
                        result = await socket.ReceiveAsync(
                            buffer.AsMemory(length, buffer.Length - length),
                            cancellationToken).ConfigureAwait(false);
                        length += result.Count;
                    }
                    while (!result.EndOfMessage);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }
                    if (result.MessageType != WebSocketMessageType.Text)
                    {
                        continue;
                    }
                    using JsonDocument message = JsonDocument.Parse(
                        buffer.AsMemory(0, length),
                        new JsonDocumentOptions { MaxDepth = 16 });
                    JsonElement root = message.RootElement;
                    string eventName = Text(root, "event");
                    if (eventName.Equals(
                            "registerPropertyInspector",
                            StringComparison.Ordinal))
                    {
                        context = Text(root, "uuid");
                        if (context.Length == 0)
                        {
                            throw new InvalidDataException(
                                "The property inspector registration is invalid.");
                        }
                        _inspectors[context] = socket;
                        Registration? registration;
                        lock (_registrations)
                        {
                            _registrations.TryGetValue(context, out registration);
                        }
                        if (registration != null)
                        {
                            await SendInspectorSettingsAsync(
                                socket,
                                context,
                                registration,
                                cancellationToken).ConfigureAwait(false);
                            await SendInspectorAsync(socket, new
                            {
                                @event = "didReceiveGlobalSettings",
                                payload = new { settings = _globalSettings },
                            }, cancellationToken).ConfigureAwait(false);
                        }
                        continue;
                    }
                    if (context.Length == 0)
                    {
                        throw new InvalidDataException(
                            "The property inspector is not registered.");
                    }
                    await HandleInspectorAsync(
                        socket,
                        context,
                        root,
                        cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception error) when (error is WebSocketException
                or IOException or JsonException or InvalidDataException)
            {
                DiagnosticLog.Debug("PropertyInspectorClosed", error.Message);
            }
            finally
            {
                if (context.Length > 0)
                {
                    _inspectors.TryRemove(context, out _);
                }
                socket.Dispose();
            }
        }

        private async Task HandleInspectorAsync(
            WebSocket socket,
            string context,
            JsonElement message,
            CancellationToken cancellationToken)
        {
            string eventName = Text(message, "event");
            Registration? registration;
            lock (_registrations)
            {
                _registrations.TryGetValue(context, out registration);
            }
            if (registration == null)
            {
                return;
            }
            JsonElement payload = message.TryGetProperty("payload", out JsonElement value)
                && value.ValueKind == JsonValueKind.Object
                    ? value : EmptyObject();
            switch (eventName)
            {
                case "setSettings":
                    if (payload.TryGetProperty("settings", out JsonElement settings))
                    {
                        registration.Action.Settings["streamDeckSettings"] =
                            settings.GetRawText();
                        await SaveJsonAsync(
                            SettingsPath(context),
                            settings,
                            cancellationToken).ConfigureAwait(false);
                        await SendSettingsAsync(
                            context,
                            registration.ActionId,
                            registration.Action,
                            registration.Context,
                            cancellationToken).ConfigureAwait(false);
                    }
                    return;
                case "getSettings":
                    await SendInspectorSettingsAsync(
                        socket,
                        context,
                        registration,
                        cancellationToken).ConfigureAwait(false);
                    return;
                case "setGlobalSettings":
                    if (payload.TryGetProperty("settings", out JsonElement global))
                    {
                        _globalSettings = global.Clone();
                        await SaveJsonAsync(
                            SettingsPath("global"),
                            global,
                            cancellationToken).ConfigureAwait(false);
                    }
                    return;
                case "getGlobalSettings":
                    await SendInspectorAsync(socket, new
                    {
                        @event = "didReceiveGlobalSettings",
                        payload = new { settings = _globalSettings },
                    }, cancellationToken).ConfigureAwait(false);
                    return;
                case "sendToPlugin":
                    await SendAsync(new
                    {
                        action = registration.ActionId,
                        @event = "sendToPlugin",
                        context,
                        payload,
                    }, cancellationToken).ConfigureAwait(false);
                    return;
                case "openUrl":
                    string url = Text(payload, "url");
                    if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                        && uri.Scheme is "https" or "http")
                    {
                        Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
                        {
                            UseShellExecute = true,
                        });
                    }
                    return;
                case "logMessage":
                    DiagnosticLog.Debug(
                        "PropertyInspectorMessage",
                        Text(payload, "message"));
                    return;
            }
        }

        private Task SendInspectorSettingsAsync(
            WebSocket socket,
            string context,
            Registration registration,
            CancellationToken cancellationToken) =>
            SendInspectorAsync(socket, new
            {
                action = registration.ActionId,
                @event = "didReceiveSettings",
                context,
                device = registration.Context.DeviceId,
                payload = new
                {
                    settings = PluginSettings(registration.Action),
                    coordinates = new
                    {
                        column = registration.Context.Column,
                        row = registration.Context.Row,
                    },
                    isInMultiAction = registration.Context.IsInMultiAction,
                },
            }, cancellationToken);

        private async Task SendInspectorAsync(
            WebSocket socket,
            object message,
            CancellationToken cancellationToken)
        {
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message);
            await _inspectorSendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    await socket.SendAsync(
                        payload,
                        WebSocketMessageType.Text,
                        true,
                        cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _inspectorSendLock.Release();
            }
        }

        private async Task ReceiveAsync(CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[1024 * 1024];
            try
            {
                while (_socket?.State == WebSocketState.Open
                    && !cancellationToken.IsCancellationRequested)
                {
                    int length = 0;
                    ValueWebSocketReceiveResult result;
                    do
                    {
                        if (length == buffer.Length)
                        {
                            throw new InvalidDataException(
                                "Stream Deck plugin message is too large.");
                        }
                        result = await _socket.ReceiveAsync(
                            buffer.AsMemory(length, buffer.Length - length),
                            cancellationToken).ConfigureAwait(false);
                        length += result.Count;
                    }
                    while (!result.EndOfMessage);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }
                    if (result.MessageType != WebSocketMessageType.Text)
                    {
                        continue;
                    }
                    using JsonDocument message = JsonDocument.Parse(
                        buffer.AsMemory(0, length),
                        new JsonDocumentOptions { MaxDepth = 16 });
                    await HandleAsync(message.RootElement, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception error) when (error is WebSocketException
                or IOException or JsonException or InvalidDataException)
            {
                DiagnosticLog.Warning(
                    "StreamDeckPluginStopped",
                    $"Stream Deck plugin '{_manifest.Name}' stopped: {error.Message}");
            }
        }

        private async Task HandleAsync(
            JsonElement message,
            CancellationToken cancellationToken)
        {
            string eventName = Text(message, "event");
            string context = Text(message, "context");
            JsonElement payload = message.TryGetProperty("payload", out JsonElement value)
                && value.ValueKind == JsonValueKind.Object
                    ? value : EmptyObject();
            Registration? registration;
            lock (_registrations)
            {
                _registrations.TryGetValue(context, out registration);
            }
            switch (eventName)
            {
                case "registerPlugin":
                    return;
                case "setTitle":
                    await UpdateStateAsync(context, registration, state =>
                        state.Title = Text(payload, "title")).ConfigureAwait(false);
                    return;
                case "setImage":
                    string image = Text(payload, "image");
                    int comma = image.IndexOf(',');
                    if (image.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
                        && comma >= 0)
                    {
                        image = image[(comma + 1)..];
                    }
                    else if (image.TrimStart().StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
                    {
                        image = Convert.ToBase64String(Encoding.UTF8.GetBytes(image));
                    }
                    else if (image.Length > 0)
                    {
                        string file = Path.GetFullPath(Path.Combine(_manifest.Directory, image));
                        string prefix = Path.GetFullPath(_manifest.Directory)
                            + Path.DirectorySeparatorChar;
                        if (file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            && File.Exists(file)
                            && new FileInfo(file).Length <= 1536 * 1024)
                        {
                            image = Convert.ToBase64String(
                                await File.ReadAllBytesAsync(file, cancellationToken)
                                    .ConfigureAwait(false));
                        }
                    }
                    if (image.Length <= 2 * 1024 * 1024)
                    {
                        await UpdateStateAsync(context, registration, state =>
                            state.IconData = image).ConfigureAwait(false);
                    }
                    return;
                case "setState":
                    await UpdateStateAsync(context, registration, state =>
                        state.Active = payload.TryGetProperty("state", out JsonElement stateValue)
                            && stateValue.TryGetInt32(out int selected)
                            && selected > 0).ConfigureAwait(false);
                    return;
                case "showAlert":
                    await UpdateStateAsync(context, registration, state =>
                        state.Color = "#FF5577").ConfigureAwait(false);
                    return;
                case "showOk":
                    await UpdateStateAsync(context, registration, state =>
                        state.Color = "#34D6C4").ConfigureAwait(false);
                    return;
                case "switchToProfile":
                    string profile = Text(payload, "profile");
                    if (profile.Length > 0)
                    {
                        await UpdateStateAsync(context, registration, state =>
                            state.ProfileId = profile).ConfigureAwait(false);
                    }
                    return;
                case "setFeedback":
                    if (payload.TryGetProperty(
                            "feedback",
                            out JsonElement feedback)
                        && feedback.ValueKind == JsonValueKind.Object)
                    {
                        string title = FeedbackText(feedback);
                        if (title.Length > 0)
                        {
                            await UpdateStateAsync(context, registration, state =>
                                state.Title = title).ConfigureAwait(false);
                        }
                    }
                    return;
                case "setFeedbackLayout":
                case "setTriggerDescription":
                    // These events describe Stream Deck+ presentation and
                    // triggers. Virtual Deck has no dial canvas, but accepting
                    // them keeps key-capable plugins connected.
                    return;
                case "sendToPropertyInspector":
                    if (registration != null
                        && _inspectors.TryGetValue(context, out WebSocket? inspector))
                    {
                        await SendInspectorAsync(inspector, new
                        {
                            action = registration.ActionId,
                            @event = "sendToPropertyInspector",
                            context,
                            payload,
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    return;
                case "setSettings":
                    if (registration != null
                        && payload.TryGetProperty("settings", out JsonElement settings))
                    {
                        registration.Action.Settings["streamDeckSettings"] =
                            settings.GetRawText();
                        await SaveJsonAsync(
                            SettingsPath(context),
                            settings,
                            cancellationToken).ConfigureAwait(false);
                    }
                    return;
                case "getSettings":
                    if (registration != null)
                    {
                        await SendSettingsAsync(
                            context,
                            registration.ActionId,
                            registration.Action,
                            registration.Context,
                            cancellationToken).ConfigureAwait(false);
                    }
                    return;
                case "setGlobalSettings":
                    if (payload.TryGetProperty("settings", out JsonElement global))
                    {
                        _globalSettings = global.Clone();
                        await SaveJsonAsync(
                            SettingsPath("global"),
                            global,
                            cancellationToken).ConfigureAwait(false);
                    }
                    return;
                case "getGlobalSettings":
                    await SendAsync(new
                    {
                        @event = "didReceiveGlobalSettings",
                        payload = new { settings = _globalSettings },
                    }, cancellationToken).ConfigureAwait(false);
                    return;
                case "openUrl":
                    string url = Text(payload, "url");
                    if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                        && uri.Scheme is "https" or "http")
                    {
                        Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
                        {
                            UseShellExecute = true,
                        });
                    }
                    return;
                case "logMessage":
                    DiagnosticLog.Debug(
                        "StreamDeckPluginMessage",
                        Text(payload, "message"));
                    return;
            }
        }

        private async Task UpdateStateAsync(
            string context,
            Registration? registration,
            Action<VirtualDeckState> update)
        {
            if (registration == null)
            {
                return;
            }
            VirtualDeckState result;
            lock (_states)
            {
                if (!_states.TryGetValue(context, out VirtualDeckState? state))
                {
                    state = new VirtualDeckState { Enabled = true };
                    _states[context] = state;
                }
                update(state);
                result = Clone(state);
            }
            await registration.OnState(result).ConfigureAwait(false);
        }

        private async Task SendSettingsAsync(
            string context,
            string actionId,
            VirtualDeckAction action,
            StreamDeckPluginContext pluginContext,
            CancellationToken cancellationToken)
        {
            await SendAsync(new
            {
                action = actionId,
                @event = "didReceiveSettings",
                context,
                device = pluginContext.DeviceId,
                payload = new
                {
                    settings = PluginSettings(action),
                    coordinates = new
                    {
                        column = pluginContext.Column,
                        row = pluginContext.Row,
                    },
                    isInMultiAction = pluginContext.IsInMultiAction,
                },
            }, cancellationToken).ConfigureAwait(false);
        }

        private async Task SendAsync(object message, CancellationToken cancellationToken)
        {
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message);
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_socket?.State != WebSocketState.Open)
                {
                    throw new IOException("The Stream Deck plugin is disconnected.");
                }
                await _socket.SendAsync(
                    payload,
                    WebSocketMessageType.Text,
                    true,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private static object Payload(
            VirtualDeckAction action,
            StreamDeckPluginContext pluginContext) => new
        {
            settings = PluginSettings(action),
            coordinates = new
            {
                column = pluginContext.Column,
                row = pluginContext.Row,
            },
            controller = "Keypad",
            isInMultiAction = pluginContext.IsInMultiAction,
            state = 0,
            userDesiredState = 0,
        };

        private static JsonElement PluginSettings(VirtualDeckAction action)
        {
            if (action.Settings.TryGetValue(
                    "streamDeckSettings",
                    out string? json))
            {
                try
                {
                    using JsonDocument document = JsonDocument.Parse(json);
                    if (document.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        return document.RootElement.Clone();
                    }
                }
                catch (JsonException)
                {
                }
            }
            return EmptyObject();
        }

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static string Text(JsonElement value, string name) =>
            value.TryGetProperty(name, out JsonElement text)
                && text.ValueKind == JsonValueKind.String
                    ? text.GetString() ?? string.Empty
                    : string.Empty;

        private static string FeedbackText(JsonElement feedback)
        {
            foreach (JsonProperty property in feedback.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    string text = property.Value.GetString() ?? string.Empty;
                    if (text.Length > 0)
                    {
                        return text;
                    }
                }
                if (property.Value.ValueKind == JsonValueKind.Number)
                {
                    return property.Value.GetRawText();
                }
            }
            return string.Empty;
        }

        private static JsonElement EmptyObject()
        {
            using JsonDocument document = JsonDocument.Parse("{}");
            return document.RootElement.Clone();
        }

        private string SettingsPath(string context)
        {
            string safe = new string(context.Select(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_'
                    ? character : '_').ToArray());
            safe = safe.Length > 180 ? safe[..180] : safe;
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScreenBridge",
                "DeckPluginSettings",
                _manifest.Uuid,
                safe + ".json");
        }

        private static JsonElement LoadJson(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    using JsonDocument document = JsonDocument.Parse(
                        File.ReadAllText(path));
                    if (document.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        return document.RootElement.Clone();
                    }
                }
            }
            catch (Exception error) when (error is IOException or JsonException)
            {
                DiagnosticLog.Warning("StreamDeckPluginSettingsInvalid", error.Message);
            }
            return EmptyObject();
        }

        private static async Task SaveJsonAsync(
            string path,
            JsonElement value,
            CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + ".tmp";
            await File.WriteAllTextAsync(
                temporary,
                value.GetRawText(),
                cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, true);
        }

        private static VirtualDeckState Clone(VirtualDeckState state) =>
            JsonSerializer.Deserialize<VirtualDeckState>(
                JsonSerializer.SerializeToUtf8Bytes(state))!;

        private sealed record Registration(
            string ActionId,
            VirtualDeckAction Action,
            StreamDeckPluginContext Context,
            Func<VirtualDeckState, Task> OnState);
    }

    private sealed class PluginManifest
    {
        public string Uuid { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string CodePath { get; set; } = string.Empty;
        public string CodePathWin { get; set; } = string.Empty;
        public string Directory { get; set; } = string.Empty;
        public List<PluginAction> Actions { get; set; } = [];
        public string Executable => !string.IsNullOrWhiteSpace(CodePathWin)
            ? CodePathWin : CodePath;
    }

    private sealed class PluginAction
    {
        public string Uuid { get; set; } = string.Empty;
        public string PropertyInspectorPath { get; set; } = string.Empty;
    }
}
