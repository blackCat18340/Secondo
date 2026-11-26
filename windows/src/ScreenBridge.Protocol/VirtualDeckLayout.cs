using System.Text.Json.Serialization;

using System.Globalization;

namespace ScreenBridge.Protocol;

public sealed class VirtualDeckLayout
{
    public const int CurrentVersion = 3;
    /// <summary>
    /// The largest grid a deck can have.
    /// </summary>
    /// <remarks>
    /// Twelve was the limit while the whole deck had to fit on the
    /// workbench at once. It does not any more -- the editor zooms and
    /// pans -- so the limit is now about what stays workable to draw and
    /// to use, not about what fits on screen.
    /// </remarks>
    public const int MaximumColumns = 100;
    public const int MaximumRows = 100;
    public int Version { get; set; } = CurrentVersion;
    public string Name { get; set; } = "Virtual Deck";
    public string DisplayLanguage { get; set; } = "en-US";
    public int Columns { get; set; } = 3;
    public int Rows { get; set; } = 2;
    public string Orientation { get; set; } = "landscape";
    /// <summary>Key size for the desktop overlay; editor and receiver rendering ignore it.</summary>
    public double KeyScale { get; set; } = 1;
    public double PanelOpacity { get; set; } = 0.92;
    public string FrameColor { get; set; } = "#191919";
    public bool HideEmptyKeys { get; set; }

    /// <summary>
    /// How a key's LCD reads: "glass", dark recessed glass with a sheen, or
    /// "pixels", the same with a faint pixel grid over it. The person
    /// chooses; anything else is glass.
    /// </summary>
    public string LcdStyle
    {
        get => _lcdStyle;
        set => _lcdStyle = value == "pixels" ? "pixels" : "glass";
    }

    private string _lcdStyle = "glass";
    public List<VirtualDeckPage> Pages { get; set; } = [];
    public string DefaultProfileId { get; set; } = string.Empty;
    public List<VirtualDeckProfile> Profiles { get; set; } = [];
    public List<VirtualDeckAsset> Assets { get; set; } = [];
}

public sealed class VirtualDeckProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Default";
    public string Application { get; set; } = string.Empty;
    public List<VirtualDeckPage> Pages { get; set; } = [];
}

/// <summary>
/// A user-supplied key image or sound. Buttons reference one by id rather than
/// embedding it, so an image reused across keys transfers once. The hash is
/// also the receiver's cache key, shared with media panel assets.
/// </summary>
public sealed class VirtualDeckAsset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Mime { get; set; } = "image/png";
    public string Path { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Length { get; set; }

    /// <summary>
    /// For a sound library entry: the key image a button adopts when it picks
    /// this sound. Either an "asset:" reference to an image in the same layout
    /// or one of the receiver's built-in glyph names. Never sent to the
    /// receiver on its own; the button's own Icon is what travels.
    /// </summary>
    public string Icon { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsImage => Mime?.ToLowerInvariant() is
        "image/png" or "image/jpeg" or "image/gif" or "image/webp" or "image/svg+xml";

    /// <summary>
    /// How a key draws this image: "photo" fills the LCD edge to edge;
    /// "appicon" stands on it in the icon box; "logo" stands on it in the
    /// smaller box a built-in mark uses. Empty for anything not an image.
    /// </summary>
    /// <remarks>
    /// A photo is a JPEG: the format photos come in and marks do not. An
    /// icon pulled from a program (kept in deck-icons) carries its own
    /// padding, so the icon box draws it at a mark's size. A logo somebody
    /// added -- a PNG, WebP or SVG cut to its edges -- has none: filled it
    /// swamped the key, and in the icon box it stood a size larger than the
    /// app icons beside it, so it takes a built-in mark's box instead.
    /// </remarks>
    [JsonIgnore]
    public string Art => !IsImage ? string.Empty
        : Path.Replace('/', '\\').Contains("\\deck-icons\\", StringComparison.OrdinalIgnoreCase) ? "appicon"
        : Mime.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ? "photo"
        : "logo";

    [JsonIgnore]
    public bool IsAudio => Mime?.ToLowerInvariant() is
        "audio/wav" or "audio/x-wav" or "audio/mpeg" or "audio/ogg"
        or "audio/flac" or "audio/mp4" or "audio/aac" or "audio/x-ms-wma";

    /// <summary>How a button names this image in its Icon field.</summary>
    public const string ReferencePrefix = "asset:";

    public static string ReferenceFor(string assetId)
    {
        return ReferencePrefix + assetId;
    }

    /// <summary>
    /// The asset id inside an Icon value, or null when the icon names one of
    /// the receiver's built-in glyphs instead.
    /// </summary>
    public static string? ReferencedId(string? icon)
    {
        return icon != null
            && icon.StartsWith(ReferencePrefix, StringComparison.Ordinal)
                ? icon[ReferencePrefix.Length..]
                : null;
    }
}

public sealed class VirtualDeckPage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Main";
    public List<VirtualDeckButton> Buttons { get; set; } = [];
}

public sealed class VirtualDeckButton
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int Column { get; set; }
    public int Row { get; set; }
    public int ColumnSpan { get; set; } = 1;
    public int RowSpan { get; set; } = 1;
    public string Title { get; set; } = string.Empty;
    public bool ShowTitle { get; set; }
    public string Icon { get; set; } = "hotkey";

    /// <summary>
    /// How large the key's icon or picture is drawn, against its default:
    /// 0.5 to 1.5. A photo that fills the key zooms in or out instead.
    /// </summary>
    public double IconScale { get; set; } = 1;

    public const double MinimumIconScale = .5;
    public const double MaximumIconScale = 1.5;

    [JsonIgnore]
    public double IconSize => double.IsFinite(IconScale)
        ? Math.Clamp(IconScale, MinimumIconScale, MaximumIconScale) : 1;

    public string Color { get; set; } = "#F0F3F5";
    public string Action { get; set; } = "hotkey";
    public string Value { get; set; } = string.Empty;
    public bool Toggle { get; set; }

    /// <summary>
    /// What this key is: an ordinary key, a knob, or a fader. A knob and a
    /// fader are dragged rather than pressed, and drive the same actions a
    /// key does, with the value they are dragged to.
    /// </summary>
    [JsonPropertyName("control")]
    public string Control { get; set; } = KeyControl;

    public const string KeyControl = "key";
    public const string DialControl = "dial";
    public const string FaderControl = "fader";
    public const string ColorControl = "color";
    public const string TrackListControl = "trackList";
    public string ExecutionMode { get; set; } = SequenceMode;
    public bool Pinned { get; set; }
    public string ActiveIcon { get; set; } = string.Empty;
    public string ActiveColor { get; set; } = string.Empty;
    public List<VirtualDeckAction> Actions { get; set; } = [];

    /// <summary>
    /// Returns the actions used at runtime. Version-one layouts stored one
    /// action directly on the button, so normalization belongs to the model
    /// instead of being reimplemented by every consumer.
    /// </summary>
    public IReadOnlyList<VirtualDeckAction> EffectiveActions() =>
        Actions.Count > 0
            ? Actions
            : [new VirtualDeckAction { Type = Action, Value = Value }];

    public bool HasAction(string type) => EffectiveActions().Any(action =>
        action.Type.Equals(type, StringComparison.OrdinalIgnoreCase));

    public const string SequenceMode = "sequence";

    /// <summary>
    /// Start every action at once instead of waiting for each to finish. A
    /// sound is awaited until it has played out, so on a key that plays a
    /// sound and does something else, sequence makes the something else wait
    /// for the sound. Each action's own delay still applies, as its start
    /// offset rather than a pause in a queue.
    /// </summary>
    public const string ParallelMode = "parallel";
    public const string RandomMode = "random";
    public const string SwitchMode = "switch";
}

public sealed class VirtualDeckAction
{
    /// <summary>
    /// Which press runs this action: "single", "double" or "long". One key
    /// can therefore hold three different things, the way a physical deck
    /// does, instead of one.
    /// </summary>
    public string Press { get; set; } = SinglePress;

    public const string SinglePress = "single";
    public const string DoublePress = "double";
    public const string LongPress = "long";

    public string Type { get; set; } = "hotkey";
    public string Value { get; set; } = string.Empty;
    public int DelayMs { get; set; }
    public VirtualDeckCondition? Condition { get; set; }
    public Dictionary<string, string> Settings { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    public string GetSetting(string key, string fallback = "") =>
        Settings.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : fallback;

    public double GetNumber(string key, double fallback) =>
        double.TryParse(
            GetSetting(key),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double value)
        && double.IsFinite(value)
            ? value
            : fallback;

    public int GetInteger(string key, int fallback) =>
        int.TryParse(
            GetSetting(key),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int value)
            ? value
            : fallback;
}

public sealed class VirtualDeckCondition
{
    public string Type { get; set; } = "always";
    public string Value { get; set; } = string.Empty;
    public bool Invert { get; set; }
}

public sealed class VirtualDeckEvent
{
    [JsonPropertyName("buttonId")]
    public string ButtonId { get; set; } = string.Empty;

    [JsonPropertyName("event")]
    public string Event { get; set; } = "press";

    [JsonPropertyName("active")]
    public bool? Active { get; set; }

    /// <summary>
    /// Where a knob or a fader was dragged to, 0 to 100. Only a "level"
    /// event carries this.
    /// </summary>
    [JsonPropertyName("level")]
    public int? Level { get; set; }

    [JsonPropertyName("color")]
    public string Color { get; set; } = string.Empty;

    [JsonPropertyName("trackId")]
    public string TrackId { get; set; } = string.Empty;
}

public sealed class VirtualDeckState
{
    public VirtualDeckState Copy() => (VirtualDeckState)MemberwiseClone();

    [JsonPropertyName("stateSession")]
    public string StateSession { get; set; } = string.Empty;

    [JsonPropertyName("sequence")]
    public long Sequence { get; set; }

    [JsonPropertyName("source")]
    public string Source { get; set; } = string.Empty;

    // confirmed, pending, unknown, stale, unavailable. An accepted command
    // is not evidence that the device has already applied it.
    [JsonPropertyName("quality")]
    public string Quality { get; set; } = "confirmed";

    [JsonPropertyName("observedAt")]
    public DateTimeOffset? ObservedAt { get; set; }

    [JsonPropertyName("profileId")]
    public string ProfileId { get; set; } = string.Empty;

    [JsonPropertyName("buttonId")]
    public string ButtonId { get; set; } = string.Empty;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("active")]
    public bool Active { get; set; }

    [JsonPropertyName("stateKnown")]
    public bool StateKnown { get; set; } = true;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("icon")]
    public string Icon { get; set; } = string.Empty;

    [JsonPropertyName("iconData")]
    public string IconData { get; set; } = string.Empty;

    [JsonPropertyName("color")]
    public string Color { get; set; } = string.Empty;

    /// <summary>
    /// Where a knob or fader sits, 0 to 1, or -1 when it is not known yet.
    /// </summary>
    [JsonPropertyName("level")]
    public double Level { get; set; } = -1;

    /// <summary>The second line: the artist under the track.</summary>
    [JsonPropertyName("subtitle")]
    public string Subtitle { get; set; } = string.Empty;

    /// <summary>
    /// How far through the track the key is, 0 to 1, or -1 for nothing to
    /// show. Every deck plugin draws this bar over the cover art.
    /// </summary>
    [JsonPropertyName("progress")]
    public double Progress { get; set; } = -1;

    [JsonPropertyName("monitor")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VirtualDeckMonitorState? Monitor { get; set; }

    [JsonPropertyName("trackList")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VirtualDeckTrackListState? TrackList { get; set; }
}

public sealed class VirtualDeckTrackListState
{
    [JsonPropertyName("contextId")]
    public string ContextId { get; set; } = string.Empty;
    [JsonPropertyName("rows")]
    public List<VirtualDeckTrackRow> Rows { get; set; } = [];
    [JsonPropertyName("hasMore")]
    public bool HasMore { get; set; }
    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;
    [JsonPropertyName("error")]
    public string Error { get; set; } = string.Empty;
}

public sealed class VirtualDeckTrackRow
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;
    [JsonPropertyName("artist")]
    public string Artist { get; set; } = string.Empty;
    [JsonPropertyName("imageUrl")]
    public string ImageUrl { get; set; } = string.Empty;
    /// <summary>
    /// The cover itself, base64, so a device that reaches only the PC (a
    /// phone on USB) still shows it. The URL alone left it a blank square.
    /// </summary>
    [JsonPropertyName("imageData")]
    public string ImageData { get; set; } = string.Empty;
    [JsonPropertyName("current")]
    public bool Current { get; set; }
    [JsonPropertyName("playing")]
    public bool Playing { get; set; }
    [JsonPropertyName("next")]
    public bool Next { get; set; }
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
    [JsonIgnore]
    public string Uri { get; set; } = string.Empty;
    [JsonIgnore]
    public int Position { get; set; }

    /// <summary>
    /// The album this song belongs to, which is the one context it carries
    /// whatever the player is doing. Never sent to a device; it exists so a
    /// song in an ad-hoc queue can still be started inside something.
    /// </summary>
    [JsonIgnore]
    public string AlbumUri { get; set; } = string.Empty;
}

public static class VirtualDeckTrackListOptions
{
    public static VirtualDeckAction? Action(VirtualDeckButton button) =>
        button.Actions.FirstOrDefault(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase));
    public static string Setting(VirtualDeckButton button, string name, string defaultValue = "") =>
        Action(button)?.GetSetting(name, defaultValue) ?? defaultValue;
    public static double FontSize(VirtualDeckButton button) => Number(button, "fontSize", 18, 10, 36);
    public static double CoverSize(VirtualDeckButton button) => Number(button, "coverSize", 40, 24, 80);
    public static bool ShowArtist(VirtualDeckButton button) => Setting(button, "showArtist", "true") != "false";
    private static double Number(VirtualDeckButton button, string name, double fallback, double min, double max) =>
        double.TryParse(Setting(button, name), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double number) && double.IsFinite(number)
                ? Math.Clamp(number, min, max) : fallback;
}

public sealed class VirtualDeckMonitorState
{
    [JsonPropertyName("hardwareIcon")]
    public string HardwareIcon => VirtualDeckMonitorIdentity.Icon(Metric);

    [JsonPropertyName("metric")]
    public string Metric { get; set; } = string.Empty;

    [JsonPropertyName("visualization")]
    public string Visualization { get; set; } = "text";

    [JsonPropertyName("value")]
    public double? Value { get; set; }

    [JsonPropertyName("minimum")]
    public double Minimum { get; set; }

    [JsonPropertyName("maximum")]
    public double Maximum { get; set; } = 100;

    [JsonPropertyName("unit")]
    public string Unit { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("decimals")]
    public int Decimals { get; set; }

    [JsonPropertyName("history")]
    public double[] History { get; set; } = [];

    [JsonPropertyName("trackColor")]
    public string TrackColor { get; set; } = "#2B393F";
}
