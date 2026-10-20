namespace ScreenBridge.Protocol;

public static class VirtualDeckButtonSemantics
{
    public static bool HasVisibleTitle(VirtualDeckButton button)
    {
        if (!(button.ShowTitle || IsLightMode(button)) || string.IsNullOrWhiteSpace(button.Title)) return false;
        string title = button.Title.Trim();
        return !IsPlaylistKey(button) || !(title.Equals("Spotify playlist", StringComparison.OrdinalIgnoreCase)
            || title == "Spotify 播放清單");
    }

    /// <summary>A key that starts one playlist, album or track.</summary>
    public static bool IsPlaylistKey(VirtualDeckButton button) => button.Actions.Count > 0
        ? button.Actions.Any(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase)
            && action.GetSetting("operation", action.Value).Equals("play", StringComparison.OrdinalIgnoreCase))
        : button.Action.Equals("spotify", StringComparison.OrdinalIgnoreCase)
            && button.Value.Equals("play", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A key that lights when it is the one playing, and is otherwise just a
    /// key: it has no off state to report.
    /// </summary>
    /// <remarks>
    /// A playlist key was drawn as a switch, so whenever anything else was
    /// playing it lit red -- the colour this deck uses for "off" -- and it
    /// flicked between red and green as Spotify's context was confirmed, went
    /// unknown and was confirmed again. Nothing is being switched off here.
    /// </remarks>
    public static bool LightsWhenActive(VirtualDeckButton button) => IsPlaylistKey(button);

    public static bool IsLightMode(VirtualDeckButton button) => button.Actions.Any(action =>
        action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase)
        && action.GetSetting("capability").Equals("lightMode", StringComparison.OrdinalIgnoreCase));

    public static bool HasToggleState(VirtualDeckButton button)
    {
        if (IsLightMode(button)) return false;
        if (button.Toggle)
        {
            return true;
        }

        return button.EffectiveActions().Any(HasToggleState);
    }

    private static bool HasToggleState(VirtualDeckAction action)
    {
        string type = action.Type.Trim().ToLowerInvariant();
        string operation = action.GetSetting("operation", action.Value)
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
                    && action.GetSetting("mediaAction", "toggle")
                        .Equals("toggle", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }
}
