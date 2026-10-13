namespace ScreenBridge.Protocol;

public static class VirtualDeckButtonSemantics
{
    public static bool HasVisibleTitle(VirtualDeckButton button)
    {
        if (!(button.ShowTitle || IsLightMode(button)) || string.IsNullOrWhiteSpace(button.Title)) return false;
        bool playlist = button.Actions.Count > 0
            ? button.Actions.Any(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase)
                && Setting(action, "operation", action.Value).Equals("play", StringComparison.OrdinalIgnoreCase))
            : button.Action.Equals("spotify", StringComparison.OrdinalIgnoreCase)
                && button.Value.Equals("play", StringComparison.OrdinalIgnoreCase);
        string title = button.Title.Trim();
        return !playlist || !(title.Equals("Spotify playlist", StringComparison.OrdinalIgnoreCase)
            || title == "Spotify 播放清單");
    }

    public static bool IsLightMode(VirtualDeckButton button) => button.Actions.Any(action =>
        action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase)
        && Setting(action, "capability", "").Equals("lightMode", StringComparison.OrdinalIgnoreCase));

    public static bool HasToggleState(VirtualDeckButton button)
    {
        if (IsLightMode(button)) return false;
        if (button.Toggle)
        {
            return true;
        }

        IReadOnlyList<VirtualDeckAction> actions = button.Actions.Count > 0
            ? button.Actions
            :
            [
                new VirtualDeckAction
                {
                    Type = button.Action,
                    Value = button.Value,
                },
            ];
        return actions.Any(HasToggleState);
    }

    private static bool HasToggleState(VirtualDeckAction action)
    {
        string type = action.Type.Trim().ToLowerInvariant();
        string operation = Setting(action, "operation", action.Value)
            .Trim()
            .ToLowerInvariant();
        return type switch
        {
            "microphone" => operation is "toggle" or "mute",
            "volume" => operation is "toggle" or "mute",
            "appvolume" => operation is "togglemute" or "mute" or "unmute",
            "smarthome" => operation is "toggle" or "on" or "off",
            "spotify" => operation is "playpause" or "shuffle" or "repeat" or "like" or "play" or "",
            "obs" => operation is "togglestream"
                or "togglerecord"
                or "togglerecordpause"
                or "togglereplaybuffer"
                or "sourcevisibility"
                or "inputmute"
                or "studiomode"
                or "filter"
                or "virtualcamera"
                || operation == "media"
                    && Setting(action, "mediaAction", "toggle")
                        .Equals("toggle", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static string Setting(
        VirtualDeckAction action,
        string key,
        string fallback)
    {
        return action.Settings.TryGetValue(key, out string? value)
            && !string.IsNullOrWhiteSpace(value)
                ? value
                : fallback;
    }
}
