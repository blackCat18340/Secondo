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
    internal const double IconRatio = 0.64;
    internal const double IconWithTitleRatio = 0.56;

    /// <summary>
    /// The share of the icon box a logo is drawn in: the box a built-in mark
    /// fills, so a logo cut to its edges stands as large as the marks and the
    /// padded app icons beside it. The receiver uses the same share.
    /// </summary>
    internal const double LogoShare = 0.65;
    internal const double TitleRatio = 0.12;
    internal const double TitleBaselineRatio = 0.075;
    internal const double PressedScale = 0.95;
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
    internal const uint TitleColor = 0xFFFFFFFF;

    // A key is a physical cap with an LCD set into it, the way a Stream Deck
    // key is. The cap is the border band, the LCD its background; state
    // shows as what the LCD shows, never as a glow. The receiver's
    // DeckStyle runs the same numbers.
    // The LCD is darker than the cap it sits in, so it reads as glass set
    // into the key rather than a shade of the same surface.
    internal const uint CapTop = 0xFF303036;
    internal const uint Cap = 0xFF1B1B1F;
    internal const uint Lcd = 0xFF1D1D22;
    internal const uint LcdEdge = 0xFF09090B;
    internal const uint LcdHover = 0xFF27272D;
    internal const uint LcdPressed = 0xFF303036;
    internal const uint LcdPressedEdge = 0xFF141417;
    internal const uint LcdEmpty = 0xFF050506;
    internal const uint LcdDisabled = 0xFF0A0A0B;
    internal const uint GlyphOff = 0xFF5C5C63;
    internal const double LcdInsetRatio = 0.055;

    internal static double LcdInset(double cell) => Math.Max(4, cell * LcdInsetRatio);

    internal static double LcdCorner(double cell) =>
        Math.Max(2, cell * CornerRatio - LcdInset(cell) * .8);

    internal static Brush CapBrush { get; } = Frozen(new LinearGradientBrush(
        FromSpec(CapTop), FromSpec(Cap), 90));

    internal static Brush GlyphOffBrush { get; } = Frozen(new SolidColorBrush(FromSpec(GlyphOff)));

    // A switch or a colour key carries a status LED set into its cap below
    // the glass: green while the switch is on, the light's own colour on a
    // colour key, dark when off. Other keys have none.
    internal const uint SwitchOn = 0xFF42F59E;
    internal const uint LedOff = 0xFF3A3A40;
    internal const double LedWidthRatio = .26;
    internal const double LedHeightRatio = .035;

    internal static readonly DependencyProperty LedProperty =
        DependencyProperty.RegisterAttached("Led", typeof(Brush), typeof(VirtualDeckStyle));

    internal static readonly DependencyProperty LedGlowProperty =
        DependencyProperty.RegisterAttached("LedGlow", typeof(Brush), typeof(VirtualDeckStyle));

    /// <summary>Shows a key's LED: lit in a colour, dark when null, absent when not shown.</summary>
    internal static void ShowLed(DependencyObject key, bool shown, Color? lit)
    {
        key.SetValue(LedProperty, !shown ? null
            : lit is Color on ? Frozen(new SolidColorBrush(on)) : Frozen(new SolidColorBrush(FromSpec(LedOff))));
        key.SetValue(LedGlowProperty, shown && lit is Color glow ? Frozen(new SolidColorBrush(glow)) : null);
    }

    /// <summary>The LCD, lit from above: brighter at the top, dark at the rim.</summary>
    internal static Brush LcdBrush(uint center = Lcd, uint edge = LcdEdge) =>
        LcdBrush(FromSpec(center), FromSpec(edge));

    internal static Brush LcdBrush(Color center, Color edge) => Frozen(new RadialGradientBrush(center, edge)
    {
        Center = new Point(.5, .3),
        GradientOrigin = new Point(.5, .3),
        RadiusX = .95,
        RadiusY = .95,
    });

    /// <summary>The glass over a key's LCD, to lay above its art.</summary>
    internal static FrameworkElement Glass(string lcdStyle, double cell) =>
        new VirtualDeckLcdGlass(lcdStyle == "pixels", cell);

    /// <summary>A key switched on: the LCD lit in the key's own colour.</summary>
    internal static Brush LitLcd(Color accent) =>
        LcdBrush(Mix(FromSpec(Lcd), accent, .28), Mix(FromSpec(LcdEdge), accent, .10));

    /// <summary>The drop a cap casts onto the panel.</summary>
    internal static System.Windows.Media.Effects.Effect CapShadow() => new System.Windows.Media.Effects.DropShadowEffect
    {
        BlurRadius = 4,
        ShadowDepth = 1.5,
        Direction = 270,
        Opacity = .55,
        Color = Colors.Black,
    };

    /// <summary>A title over key art: white on a shadow, readable on anything.</summary>
    internal static System.Windows.Media.Effects.Effect TitleShadow() => new System.Windows.Media.Effects.DropShadowEffect
    {
        BlurRadius = 2,
        ShadowDepth = 1,
        Direction = 270,
        Opacity = .95,
        Color = Colors.Black,
    };

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static T Frozen<T>(T brush) where T : Freezable
    {
        brush.Freeze();
        return brush;
    }
}
