using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using ScreenBridge.Audio;
using ScreenBridge.Protocol;
using System.ComponentModel;

namespace ScreenBridge.Host.Input;

internal static class VirtualDeckActionExecutor
{
    private const uint InputKeyboard = 1;
    private const uint KeyUp = 0x0002;
    private const uint Unicode = 0x0004;
    private const uint Scancode = 0x0008;
    private const uint ExtendedKey = 0x0001;

    /// <summary>
    /// Keys that live on the grey island or the right of the keyboard. They
    /// share a scan code with the numeric keypad, and without this flag an
    /// application reads Up as Numpad 8.
    /// </summary>
    private static readonly ushort[] Extended =
    [
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E,
        0x2C, 0x90, 0x6F, 0x0D, 0xA3, 0xA5, 0x5B, 0x5C, 0x5D,
        0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7,
        0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xAB, 0xAC,
    ];

    private static readonly IReadOnlyDictionary<string, ushort> NamedKeys =
        new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["CTRL"] = 0x11,
            ["CONTROL"] = 0x11,
            ["SHIFT"] = 0x10,
            ["ALT"] = 0x12,
            ["WIN"] = 0x5B,
            ["WINDOWS"] = 0x5B,
            ["ENTER"] = 0x0D,
            ["ESC"] = 0x1B,
            ["ESCAPE"] = 0x1B,
            ["TAB"] = 0x09,
            ["SPACE"] = 0x20,
            ["BACKSPACE"] = 0x08,
            ["DELETE"] = 0x2E,
            ["HOME"] = 0x24,
            ["END"] = 0x23,
            ["PAGEUP"] = 0x21,
            ["PAGEDOWN"] = 0x22,
            ["UP"] = 0x26,
            ["DOWN"] = 0x28,
            ["LEFT"] = 0x25,
            ["RIGHT"] = 0x27,
            ["INSERT"] = 0x2D,
            ["PRINTSCREEN"] = 0x2C,
            ["PAUSE"] = 0x13,
            ["CAPSLOCK"] = 0x14,
            ["NUMLOCK"] = 0x90,
            ["SCROLLLOCK"] = 0x91,
            ["APPS"] = 0x5D,
            ["MENU"] = 0x5D,
            ["NUMPAD0"] = 0x60,
            ["NUMPAD1"] = 0x61,
            ["NUMPAD2"] = 0x62,
            ["NUMPAD3"] = 0x63,
            ["NUMPAD4"] = 0x64,
            ["NUMPAD5"] = 0x65,
            ["NUMPAD6"] = 0x66,
            ["NUMPAD7"] = 0x67,
            ["NUMPAD8"] = 0x68,
            ["NUMPAD9"] = 0x69,
            ["MULTIPLY"] = 0x6A,
            ["ADD"] = 0x6B,
            ["SEPARATOR"] = 0x6C,
            ["SUBTRACT"] = 0x6D,
            ["DECIMAL"] = 0x6E,
            ["DIVIDE"] = 0x6F,
            ["VOLUME_MUTE"] = 0xAD,
            ["VOLUME_DOWN"] = 0xAE,
            ["VOLUME_UP"] = 0xAF,
            ["MEDIA_NEXT"] = 0xB0,
            ["MEDIA_PREVIOUS"] = 0xB1,
            ["MEDIA_STOP"] = 0xB2,
            ["MEDIA_PLAY_PAUSE"] = 0xB3,
            ["BROWSER_BACK"] = 0xA6,
            ["BROWSER_FORWARD"] = 0xA7,
            ["BROWSER_REFRESH"] = 0xA8,
            ["BROWSER_STOP"] = 0xA9,
            ["BROWSER_SEARCH"] = 0xAA,
            ["BROWSER_FAVORITES"] = 0xAB,
            ["BROWSER_HOME"] = 0xAC,
            ["LAUNCH_MAIL"] = 0xB4,
            ["LAUNCH_MEDIA"] = 0xB5,
            ["LAUNCH_APP1"] = 0xB6,
            ["LAUNCH_APP2"] = 0xB7,
            ["SEMICOLON"] = 0xBA,
            ["PLUS"] = 0xBB,
            ["COMMA"] = 0xBC,
            ["MINUS"] = 0xBD,
            ["PERIOD"] = 0xBE,
            ["SLASH"] = 0xBF,
            ["BACKTICK"] = 0xC0,
            ["LBRACKET"] = 0xDB,
            ["BACKSLASH"] = 0xDC,
            ["RBRACKET"] = 0xDD,
            ["QUOTE"] = 0xDE,
        };

    internal static void Execute(VirtualDeckButton button)
    {
        ExecuteAsync(button, null, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    internal static async Task ExecuteAsync(
        VirtualDeckButton button,
        bool? active,
        CancellationToken cancellationToken)
    {
        _ = await ExecuteWithStateAsync(button, active, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static Task<VirtualDeckState?> ExecuteWithStateAsync(
        VirtualDeckButton button,
        bool? active,
        CancellationToken cancellationToken)
    {
        return ExecuteWithStateAsync(
            button,
            active,
            VirtualDeckAction.SinglePress,
            null,
            cancellationToken);
    }

    internal static Task<VirtualDeckState?> ExecuteWithStateAsync(
        VirtualDeckButton button,
        bool? active,
        string press,
        CancellationToken cancellationToken)
    {
        return ExecuteWithStateAsync(
            button,
            active,
            press,
            null,
            cancellationToken);
    }

    /// <summary>
    /// A knob or a fader was dragged to a value. It runs the same actions a
    /// key does, with that value handed to whichever of them takes one, so
    /// nothing needed a separate kind of action.
    /// </summary>
    internal static async Task<VirtualDeckState?> ExecuteLevelAsync(
        VirtualDeckButton button,
        int level,
        StreamDeckPluginContext? pluginContext,
        CancellationToken cancellationToken)
    {
        int wanted = Math.Clamp(level, 0, 100);
        VirtualDeckButton copy = CloneForLevel(button, wanted);
        VirtualDeckState? state = await ExecuteWithStateAsync(
                copy,
                null,
                VirtualDeckAction.SinglePress,
                pluginContext,
                cancellationToken)
            .ConfigureAwait(false);
        state ??= new VirtualDeckState { Enabled = true };
        if (SpotifyClient.ButtonOperation(button) == "nowplaying"
            && button.Actions.Any(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase)))
        {
            SpotifyClient.SpotifySnapshot? snapshot = await SpotifyClient.ReadSnapshotAsync(cancellationToken, includeArtwork: false).ConfigureAwait(false);
            return snapshot == null ? state : SpotifyClient.StateForButton(button, snapshot, false);
        }
        state.Level = wanted / 100.0;
        return state;
    }

    internal static async Task<VirtualDeckState?> ExecuteColorAsync(
        VirtualDeckButton button, string color, CancellationToken cancellationToken)
    {
        if (button.Control != VirtualDeckButton.ColorControl
            || !VirtualDeckColor.TryParse(color, out int rgb))
            throw new InvalidDataException("Invalid Virtual Deck colour selection.");
        VirtualDeckState? state = null;
        foreach (VirtualDeckAction source in button.Actions.Where(action =>
            action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase)))
        {
            source.Settings.TryGetValue("device", out string? deviceId);
            source.Settings.TryGetValue("capability", out string? capabilityId);
            var capability = ScreenBridge.Host.SmartHome.SmartHome.Find(deviceId ?? "")?.Capability(capabilityId ?? "");
            if (capability?.IsColour != true)
                throw new InvalidDataException("This action does not control an RGB light.");
            var action = new VirtualDeckAction
            {
                Type = source.Type,
                Value = "choose",
                Settings = new Dictionary<string, string>(source.Settings, StringComparer.OrdinalIgnoreCase),
            };
            action.Settings["operation"] = "choose";
            action.Settings["option"] = VirtualDeckColor.Channels(rgb);
            state = await ScreenBridge.Host.SmartHome.SmartHome.ExecuteAsync(action, null, cancellationToken)
                .ConfigureAwait(false);
            if (state is { Enabled: false }) break;
        }
        return state ?? throw new InvalidDataException("The colour picker has no RGB action.");
    }

    /// <summary>
    /// The same key with the dragged value written into the settings each
    /// action reads it from, and the operation switched to the one that
    /// takes an absolute value.
    /// </summary>
    private static VirtualDeckButton CloneForLevel(
        VirtualDeckButton button,
        int level)
    {
        var copy = new VirtualDeckButton
        {
            Id = button.Id,
            Title = button.Title,
            Icon = button.Icon,
            Color = button.Color,
            Action = button.Action,
            Value = button.Value,
            ExecutionMode = button.ExecutionMode,
        };
        string text = level.ToString(CultureInfo.InvariantCulture);
        foreach (VirtualDeckAction source in button.EffectiveActions())
        {
            var action = new VirtualDeckAction
            {
                Type = source.Type,
                Value = source.Value,
                Press = source.Press,
                DelayMs = source.DelayMs,
                Condition = source.Condition,
            };
            foreach (KeyValuePair<string, string> setting in source.Settings)
            {
                action.Settings[setting.Key] = setting.Value;
            }
            action.Settings["level"] = text;
            action.Settings["value"] = text;
            // What a drag means depends on what is being dragged. On a
            // Spotify key it was always the volume, which is right for a
            // volume fader and wrong for the now-playing key, where the thing
            // under the finger is the progress bar.
            bool nowPlaying = source.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase)
                && (source.Settings.TryGetValue("operation", out string? spotifyOperation)
                    ? spotifyOperation
                    : source.Value)
                    .Trim()
                    .Equals("nowplaying", StringComparison.OrdinalIgnoreCase);
            action.Value = source.Type.ToLowerInvariant() switch
            {
                "appvolume" or "brightness" => "set",
                "spotify" => nowPlaying ? "seek" : "volume",
                "smarthome" => "brightness",
                "midi" => source.Value.Length > 0 ? source.Value : "cc",
                _ => source.Value,
            };
            if (source.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase))
            {
                // The operation setting outranks the value, so the copied one
                // has to move too or the drag would still be a volume change.
                action.Settings["operation"] = action.Value;
            }
            if (source.Type.Equals("midi", StringComparison.OrdinalIgnoreCase))
            {
                // A control change carries the value as its second byte.
                action.Settings["velocity"] = ((int)Math.Round(level * 127 / 100.0))
                    .ToString(CultureInfo.InvariantCulture);
            }
            copy.Actions.Add(action);
        }
        return copy;
    }

    internal static async Task<VirtualDeckState?> ExecuteWithStateAsync(
        VirtualDeckButton button,
        bool? active,
        string press,
        StreamDeckPluginContext? pluginContext,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<VirtualDeckAction> actions = SelectPress(button, press)
            .Where(action => ConditionMatches(action.Condition, active))
            .ToArray();
        if (string.Equals(
                button.ExecutionMode,
                VirtualDeckButton.RandomMode,
                StringComparison.OrdinalIgnoreCase)
            && actions.Count > 1)
        {
            actions = [actions[Random.Shared.Next(actions.Count)]];
        }
        if (string.Equals(
                button.ExecutionMode,
                VirtualDeckButton.ParallelMode,
                StringComparison.OrdinalIgnoreCase)
            && actions.Count > 1)
        {
            // Everything starts together. A delay is still honoured, but as
            // this action's own offset from the press rather than a pause the
            // rest of the key has to sit through.
            VirtualDeckState?[] results = await Task.WhenAll(actions.Select(
                    action => RunAfterDelayAsync(action, active, pluginContext, cancellationToken)))
                .ConfigureAwait(false);
            return results.LastOrDefault(result => result != null);
        }
        VirtualDeckState? state = null;
        foreach (VirtualDeckAction action in actions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VirtualDeckState? next = await RunAfterDelayAsync(
                    action,
                    active,
                    pluginContext,
                    cancellationToken)
                .ConfigureAwait(false);
            state = next ?? state;
        }
        return state;
    }

    private static async Task<VirtualDeckState?> RunAfterDelayAsync(
        VirtualDeckAction action,
        bool? active,
        StreamDeckPluginContext? pluginContext,
        CancellationToken cancellationToken)
    {
        if (action.DelayMs > 0)
        {
            await Task.Delay(
                    Math.Clamp(action.DelayMs, 0, 60_000),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        return await ExecuteActionAsync(action, active, pluginContext, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The actions a press should run. A key with nothing assigned to double
    /// or long press still does its normal thing rather than going dead,
    /// because a key that ignores a press reads as broken.
    /// </summary>
    private static IReadOnlyList<VirtualDeckAction> SelectPress(
        VirtualDeckButton button,
        string press)
    {
        IReadOnlyList<VirtualDeckAction> all = button.EffectiveActions();
        string wanted = string.IsNullOrWhiteSpace(press)
            ? VirtualDeckAction.SinglePress
            : press.Trim().ToLowerInvariant();
        VirtualDeckAction[] matching = [.. all.Where(action =>
            PressOf(action).Equals(wanted, StringComparison.Ordinal))];
        if (matching.Length > 0)
        {
            return matching;
        }
        return [.. all.Where(action => PressOf(action).Equals(
            VirtualDeckAction.SinglePress,
            StringComparison.Ordinal))];
    }

    private static string PressOf(VirtualDeckAction action)
    {
        return string.IsNullOrWhiteSpace(action.Press)
            ? VirtualDeckAction.SinglePress
            : action.Press.Trim().ToLowerInvariant();
    }

    private static async Task<VirtualDeckState?> ExecuteActionAsync(
        VirtualDeckAction definition,
        bool? active,
        StreamDeckPluginContext? pluginContext,
        CancellationToken cancellationToken)
    {
        string action = definition.Type.Trim().ToLowerInvariant();
        string value = definition.Value.Trim();
        switch (action)
        {
            case "hotkey":
                SendChord(value);
                break;
            case "keydown":
                // Press and hold, for push to talk or a game key that has to
                // stay down while something else happens.
                HoldChord(value, down: true);
                break;
            case "keyup":
                HoldChord(value, down: false);
                break;
            case "launch":
            case "url":
                Launch(value);
                break;
            case "text":
                SendText(definition.Value);
                break;
            case "media":
                SendVirtualKey(value.ToLowerInvariant() switch
                {
                    "next" => 0xB0,
                    "previous" => 0xB1,
                    "stop" => 0xB2,
                    _ => 0xB3,
                });
                break;
            case "volume":
                SendVirtualKey(value.ToLowerInvariant() switch
                {
                    "down" => 0xAE,
                    "up" => 0xAF,
                    _ => 0xAD,
                });
                break;
            case "microphone":
                return new VirtualDeckState
                {
                    Active = SystemAudioState.SetDefaultCaptureMute(value),
                    Enabled = true,
                };
            case "system":
                ExecuteSystemAction(value);
                break;
            case "midi":
                return new VirtualDeckState { Enabled = true, Title = MidiOutput.Send(
                    definition.GetSetting("port"), value,
                    int.TryParse(definition.GetSetting("channel", "1"), out int channel) ? channel : 1,
                    int.TryParse(definition.GetSetting("first", definition.GetSetting(value == "cc" ? "controller" : value == "program" ? "program" : "note", "60")), out int first) ? first : 60,
                    int.TryParse(definition.GetSetting("velocity", definition.GetSetting("second", definition.GetSetting("value", "127"))), out int second) ? second : 127) };
            case "appvolume":
                return AppVolumeAction(definition, value);
            case "brightness":
                return new VirtualDeckState
                {
                    Enabled = true,
                    Title = ScreenBridge.Windows.DisplayBrightness
                        .Apply(
                            int.TryParse(
                                definition.GetSetting("level"),
                                out int wanted)
                                ? wanted
                                : null,
                            value.Equals(
                                "down",
                                StringComparison.OrdinalIgnoreCase)
                                ? -10
                                : 10)
                        .ToString(CultureInfo.InvariantCulture) + "%",
                };
            case "close":
                WindowActions.Close(value);
                break;
            case "script":
                ScriptAction.Run(definition);
                break;
            case "spotify":
                return await SpotifyClient.ExecuteAsync(
                        definition,
                        cancellationToken)
                    .ConfigureAwait(false);
            case "windowhotkey":
                WindowActions.SendChordTo(
                    definition.GetSetting("window"),
                    value);
                break;
            case "windowplace":
                WindowActions.Place(
                    definition.GetSetting("window"),
                    value,
                    int.TryParse(
                        definition.GetSetting("display", "0"),
                        out int screen) ? screen : 0);
                break;
            case "windowmove":
                WindowActions.Arrange(
                    definition.GetSetting("window"),
                    value,
                    int.TryParse(
                        definition.GetSetting("display", "0"),
                        out int display) ? display : 0);
                break;
            case "audiodevice":
                return new VirtualDeckState
                {
                    Enabled = true,
                    Title = ScreenBridge.Audio.DefaultAudioDevice.Toggle(
                        value,
                        definition.GetSetting("alternate"),
                        definition.GetSetting("direction")
                            .Equals(
                                "recording",
                                StringComparison.OrdinalIgnoreCase)),
                };
            case "soundboard":
                await ExecuteSoundboardAsync(
                        definition,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "http":
                await VirtualDeckNetworkActions.SendHttpAsync(
                        definition,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "obs":
                return await VirtualDeckNetworkActions.SendObsAsync(
                        definition,
                        cancellationToken)
                    .ConfigureAwait(false);
            case "smarthome":
                return await ScreenBridge.Host.SmartHome.SmartHome.ExecuteAsync(
                        definition,
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);
            case "delay":
                if (int.TryParse(value, out int delay))
                {
                    await Task.Delay(
                            Math.Clamp(delay, 0, 60_000),
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                break;
            case "plugin":
                return await VirtualDeckPluginRunner.ExecuteAsync(
                        definition,
                        pluginContext,
                        cancellationToken)
                    .ConfigureAwait(false);
            case "none":
            case "monitor":
            case "page":
            case "back":
            case "home":
                break;
            default:
                throw new InvalidOperationException(
                    $"Unsupported Virtual Deck action '{definition.Type}'.");
        }
        return null;
    }

    private static Task ExecuteSoundboardAsync(
        VirtualDeckAction action,
        CancellationToken cancellationToken)
    {
        string operation = action.GetSetting("operation", action.Value)
            .ToLowerInvariant();
        if (operation == "stop")
        {
            SoundboardAudio.StopAll();
            return Task.CompletedTask;
        }

        string file = action.GetSetting("file");
        if (string.IsNullOrWhiteSpace(file))
        {
            throw new InvalidOperationException(
                "Choose a sound file for this soundboard button.");
        }

        if (operation == "stopfile")
        {
            SoundboardAudio.Stop(file);
            return Task.CompletedTask;
        }

        // One key that starts the sound and stops it again, which is what a
        // play button on anything else does.
        if (operation == "toggle" && SoundboardAudio.IsPlaying(file))
        {
            SoundboardAudio.Stop(file);
            return Task.CompletedTask;
        }

        return SoundboardAudio.PlayAsync(
            new SoundboardPlaybackRequest
            {
                FilePath = file,
                Volume = Percentage(action, "volume", 100),
            },
            cancellationToken);
    }

    private static float Percentage(
        VirtualDeckAction action,
        string key,
        float fallback)
    {
        float value = float.TryParse(
            action.GetSetting(key, fallback.ToString(CultureInfo.InvariantCulture)),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out float parsed)
                ? parsed
                : fallback;
        return Math.Clamp(value / 100, 0, 2);
    }

    private static bool ConditionMatches(
        VirtualDeckCondition? condition,
        bool? active)
    {
        if (condition == null
            || condition.Type.Equals("always", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        string type = condition.Type.Trim().ToLowerInvariant();
        string value = condition.Value.Trim();
        bool result = type switch
        {
            "active" => active == true,
            "inactive" => active == false,
            "fileexists" => File.Exists(value) || Directory.Exists(value),
            "processrunning" => IsProcessRunning(value),
            "foregroundprocess" => IsForegroundProcess(value),
            _ => false,
        };
        return condition.Invert ? !result : result;
    }

    private static bool IsProcessRunning(string value)
    {
        string name = Path.GetFileNameWithoutExtension(value);
        if (name.Length == 0)
        {
            return false;
        }
        Process[] processes = Process.GetProcessesByName(name);
        foreach (Process process in processes)
        {
            process.Dispose();
        }
        return processes.Length > 0;
    }

    private static bool IsForegroundProcess(string value)
    {
        nint window = GetForegroundWindow();
        if (window == 0)
        {
            return false;
        }
        _ = GetWindowThreadProcessId(window, out uint processId);
        try
        {
            using Process process = Process.GetProcessById(
                checked((int)processId));
            string expected = Path.GetFileNameWithoutExtension(value);
            return process.ProcessName.Equals(
                expected,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// One application's volume, so the game goes quiet without the call
    /// going quiet with it.
    /// </summary>
    private static VirtualDeckState AppVolumeAction(
        VirtualDeckAction definition,
        string value)
    {
        string app = definition.GetSetting("app");
        if (app.Length == 0)
        {
            throw new InvalidOperationException(
                "Name the application this key should turn up or down.");
        }
        string what = value.Trim().ToLowerInvariant();
        if (what is "mute" or "unmute" or "togglemute")
        {
            bool muted = ScreenBridge.Audio.AppVolume.Mute(
                app,
                what switch
                {
                    "mute" => true,
                    "unmute" => false,
                    _ => null,
                });
            return new VirtualDeckState { Enabled = true, Active = muted };
        }
        int step = int.TryParse(
            definition.GetSetting("step", "10"),
            out int parsed)
                ? Math.Clamp(Math.Abs(parsed), 1, 100)
                : 10;
        int? level = what == "set"
            && int.TryParse(definition.GetSetting("level"), out int wanted)
                ? wanted
                : null;
        int now = ScreenBridge.Audio.AppVolume.Apply(
            app,
            level,
            what == "down" ? -step : step);
        return new VirtualDeckState
        {
            Enabled = true,
            Title = now.ToString(CultureInfo.InvariantCulture) + "%",
        };
    }

    private static void ExecuteSystemAction(string value)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "showdesktop":
                SendChord("WIN+D");
                break;
            case "taskmanager":
                SendChord("CTRL+SHIFT+ESC");
                break;
            case "lock":
                if (!LockWorkStation())
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                break;
            case "sleep":
                if (!SetSuspendState(false, false, false))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                break;
            case "displayoff":
                _ = SendMessage(
                    new nint(0xFFFF),
                    0x0112,
                    new nint(0xF170),
                    new nint(2));
                break;
            case "restart":
                StartShutdown("/r /t 0");
                break;
            case "shutdown":
                StartShutdown("/s /t 0");
                break;
            case "signout":
            case "logoff":
                StartShutdown("/l");
                break;
            case "extend":
            case "duplicate":
            case "internal":
            case "external":
                // Windows ships the display switcher; driving it is both
                // shorter and safer than rewriting the display topology.
                DisplaySwitch(value.Trim().ToLowerInvariant());
                break;
            default:
                throw new InvalidOperationException(
                    $"Unsupported system action '{value}'.");
        }
    }

    private static void StartShutdown(string arguments)
    {
        _ = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "shutdown.exe"),
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException(
            "Windows could not start the requested power action.");
    }

    private static void Launch(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048)
        {
            throw new InvalidOperationException(
                "The Virtual Deck launch target is invalid.");
        }
        Process.Start(new ProcessStartInfo
        {
            FileName = value,
            UseShellExecute = true,
        });
    }

    internal static void SendChordPublic(string chord) => SendChord(chord);

    private static void SendChord(string chord)
    {
        ushort[] keys = ChordKeys(chord);
        var inputs = new INPUT[keys.Length * 2];
        for (int index = 0; index < keys.Length; index++)
        {
            inputs[index] = KeyboardInput(keys[index], 0);
            inputs[inputs.Length - 1 - index] = KeyboardInput(
                keys[index],
                KeyUp);
        }
        Send(inputs);
    }

    private static ushort[] ChordKeys(string chord)
    {
        // "CTRL++" means control and the plus key: the separator eats one
        // of them, so an empty piece is the plus itself.
        string[] pieces = chord.Split('+', StringSplitOptions.TrimEntries);
        var written = new List<string>();
        for (int index = 0; index < pieces.Length; index++)
        {
            if (pieces[index].Length > 0)
            {
                written.Add(pieces[index]);
            }
            else if (index > 0 && index < pieces.Length - 1)
            {
                written.Add("PLUS");
                index++;
            }
        }
        ushort[] keys = written.Select(ParseKey).ToArray();
        if (keys.Length == 0 || keys.Length > 16)
        {
            throw new InvalidOperationException(
                "The Virtual Deck shortcut is invalid.");
        }
        return keys;
    }

    /// <summary>
    /// Presses a chord without releasing it, or releases one that is held.
    /// Modifiers go down first and come up last, as they would by hand.
    /// </summary>
    private static void HoldChord(string chord, bool down)
    {
        ushort[] keys = ChordKeys(chord);
        var inputs = new INPUT[keys.Length];
        for (int index = 0; index < keys.Length; index++)
        {
            ushort key = down ? keys[index] : keys[keys.Length - 1 - index];
            inputs[index] = KeyboardInput(key, down ? 0 : KeyUp);
        }
        Send(inputs);
    }

    private static ushort ParseKey(string value)
    {
        if (NamedKeys.TryGetValue(value, out ushort named))
        {
            return named;
        }
        if (value.Length == 1)
        {
            char character = char.ToUpperInvariant(value[0]);
            if (character is >= 'A' and <= 'Z'
                || character is >= '0' and <= '9')
            {
                return character;
            }
            // The punctuation keys, written as themselves. Naming them was
            // the only way before, and nobody writes SEMICOLON.
            ushort punctuation = character switch
            {
                ';' or ':' => 0xBA,
                '=' => 0xBB,
                ',' or '<' => 0xBC,
                '-' or '_' => 0xBD,
                '.' or '>' => 0xBE,
                '/' or '?' => 0xBF,
                '`' or '~' => 0xC0,
                '[' or '{' => 0xDB,
                '\\' or '|' => 0xDC,
                ']' or '}' => 0xDD,
                '\'' or '"' => 0xDE,
                _ => 0,
            };
            if (punctuation != 0)
            {
                return punctuation;
            }
        }
        if (value.Length is 2 or 3
            && value[0] is 'F' or 'f'
            && int.TryParse(value[1..], out int function)
            && function is >= 1 and <= 24)
        {
            return checked((ushort)(0x70 + function - 1));
        }
        if (value.StartsWith("VK_", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(
                value.AsSpan(3),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out ushort virtualKey)
            && virtualKey is > 0 and <= 0xFE)
        {
            return virtualKey;
        }
        throw new InvalidOperationException(
            $"Unsupported shortcut key '{value}'.");
    }

    /// <summary>The Win+P choices, by the names Windows uses for them.</summary>
    private static void DisplaySwitch(string mode)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "DisplaySwitch.exe",
            Arguments = mode switch
            {
                "duplicate" => "/clone",
                "internal" => "/internal",
                "external" => "/external",
                _ => "/extend",
            },
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        process?.WaitForExit(5000);
    }

    private static void SendVirtualKey(ushort key)
    {
        Send([
            KeyboardInput(key, 0),
            KeyboardInput(key, KeyUp),
        ]);
    }

    private static void SendText(string value)
    {
        if (value.Length > 16_384)
        {
            throw new InvalidOperationException(
                "Virtual Deck text is too long.");
        }
        var inputs = new List<INPUT>(value.Length * 2);
        foreach (char character in value)
        {
            inputs.Add(UnicodeInput(character, 0));
            inputs.Add(UnicodeInput(character, KeyUp));
        }
        if (inputs.Count > 0)
        {
            Send(inputs.ToArray());
        }
    }

    private static INPUT UnicodeInput(char character, uint flags)
    {
        return new INPUT
        {
            Type = InputKeyboard,
            Data = new INPUTUNION
            {
                Keyboard = new KEYBDINPUT
                {
                    ScanCode = character,
                    Flags = flags | Unicode,
                },
            },
        };
    }

    private static INPUT KeyboardInput(ushort key, uint flags)
    {
        // The scan code matters: a game reading the keyboard through
        // DirectInput or raw input never sees a virtual key on its own, so
        // without this a shortcut works everywhere except where it is most
        // wanted.
        ushort scan = (ushort)MapVirtualKey(key, MapVirtualKeyToScanEx);
        if (Extended.Contains(key))
        {
            flags |= ExtendedKey;
        }
        return new INPUT
        {
            Type = InputKeyboard,
            Data = new INPUTUNION
            {
                Keyboard = new KEYBDINPUT
                {
                    VirtualKey = key,
                    ScanCode = scan,
                    Flags = scan == 0 ? flags : flags | Scancode,
                },
            },
        };
    }

    private const uint MapVirtualKeyToScanEx = 4;

    [DllImport("user32.dll", SetLastError = false)]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    private static void Send(INPUT[] inputs)
    {
        uint sent = SendInput(
            checked((uint)inputs.Length),
            inputs,
            Marshal.SizeOf<INPUT>());
        if (sent != (uint)inputs.Length)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        internal uint Type;
        internal INPUTUNION Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)]
        internal MOUSEINPUT Mouse;

        [FieldOffset(0)]
        internal KEYBDINPUT Keyboard;

        [FieldOffset(0)]
        internal HARDWAREINPUT Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        internal int X;
        internal int Y;
        internal uint MouseData;
        internal uint Flags;
        internal uint Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        internal ushort VirtualKey;
        internal ushort ScanCode;
        internal uint Flags;
        internal uint Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        internal uint Message;
        internal ushort ParameterLow;
        internal ushort ParameterHigh;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(
        uint inputCount,
        [In] INPUT[] inputs,
        int inputSize);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        nint window,
        out uint processId);

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.Bool)] bool hibernate,
        [MarshalAs(UnmanagedType.Bool)] bool forceCritical,
        [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(
        nint window,
        uint message,
        nint wParam,
        nint lParam);
}
