using System.Windows.Media;

namespace ScreenBridge.App;

internal static class VirtualDeckStyle
{
    /// <summary>The base key size at 100%; grid counts do not change it.</summary>
    internal const double DesktopCell = 96;

    /// <summary>The colour a packed 0xAARRGGBB spec stands for.</summary>
    internal static Color FromSpec(uint argb) => Color.FromArgb(
        (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    // Measured from Elgato's 3 x 2 Virtual Stream Deck presentation:
    // an 80 px key uses an 18 px gutter and a 20 px frame inset.
    internal const double GapRatio = 0.225;
    internal const double PanelPaddingRatio = 0.25;
    internal const double PanelCornerRatio = 0.20;
    internal const double CornerRatio = 0.19;
    internal const double BorderRatio = 0.025;
    internal const double ShadowOffsetRatio = 0.012;
    internal const double IconRatio = 0.64;
    internal const double IconWithTitleRatio = 0.56;
    internal const double TitleRatio = 0.12;
    internal const double TitleBaselineRatio = 0.075;
    internal const double PressedScale = 0.95;
    internal const double DefaultKeyScale = 1.0;
    internal const double MinimumKeyScale = 0.64;
    internal const double PlaybackPadding = 0.10;
    internal const double PlaybackCover = 0.85;
    internal const double PlaybackTitle = 0.215;
    internal const double PlaybackArtist = 0.164;
    internal const double PlaybackTrack = 0.035;
    internal const double PlaybackSeekTarget = 0.22;
    internal const double PlaybackThumb = 0.08;
    internal const uint PlaybackAccent = 0xFF1DB954;

    internal const uint DeckBackground = 0xFF050607;
    internal const uint FaceTop = 0xFF0D1012;
    internal const uint FaceBottom = 0xFF020304;
    internal const uint FaceBorder = 0xFF4F555A;
    internal const uint HoverTop = 0xFF182024;
    internal const uint HoverBottom = 0xFF06090A;
    internal const uint HoverBorder = 0xFF667178;
    internal const uint ActiveTop = 0xFF182328;
    internal const uint ActiveBottom = 0xFF071013;
    internal const uint ActiveBorder = 0xFF5B6870;
    internal const uint ToggleOnTop = 0xFF092117;
    internal const uint ToggleOnBottom = 0xFF020C08;
    internal const uint ToggleOnBorder = 0xFF42F59E;
    internal const uint ToggleOffTop = 0xFF26090F;
    internal const uint ToggleOffBottom = 0xFF0E0305;
    internal const uint ToggleOffBorder = 0xFFFF4D67;
    internal const uint PressedTop = 0xFF263238;
    internal const uint PressedBottom = 0xFF0E171B;
    internal const uint PressedBorder = 0xFF7A8A92;
    internal const uint DisabledTop = 0xFF0A0C0D;
    internal const uint DisabledBottom = 0xFF050607;
    internal const uint DisabledBorder = 0xFF29292B;
    internal const uint TitleColor = 0xFFFFFFFF;
    internal const uint DisabledContentColor = 0xFF62676C;

    internal readonly record struct KeypadLayout(
        string Name,
        int Columns,
        int Rows);

    internal static IReadOnlyList<KeypadLayout> KeypadLayouts { get; } =
    [
        new("6 × 3", 6, 3),
        new("5 × 3", 5, 3),
        new("4 × 3", 4, 3),
        new("3 × 2", 3, 2),
        new("8 × 4", 8, 4),
        new("10 × 5", 10, 5),
        new("12 × 6", 12, 6),
        new("8 × 8", 8, 8),
        new("10 × 10", 10, 10),
        new("12 × 12", 12, 12),
        new("3 × 6", 3, 6),
        new("4 × 8", 4, 8),
        new("6 × 12", 6, 12),
    ];

}
