namespace ScreenBridge.App;

/// <summary>
/// The glass over a key's LCD, drawn above its art: the recess shading the
/// top inside edge, a black rim, a diagonal sheen and, in the pixel look, a
/// faint pixel grid. The receiver's paintDeckGlass draws the same.
/// </summary>
/// <remarks>
/// Laid as the last child of the key's content, which is already clipped to
/// the LCD's rounded rectangle, so it never reaches the cap.
/// </remarks>
internal sealed class VirtualDeckLcdGlass : FrameworkElement
{
    private static readonly Brush Sheen = Frozen(new LinearGradientBrush(
        new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(23, 255, 255, 255), 0),
            new GradientStop(Color.FromArgb(8, 255, 255, 255), .38),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), .39),
        },
        new Point(0, 0), new Point(1, 1)));

    private static readonly Brush Recess = Frozen(new LinearGradientBrush(
        Color.FromArgb(0xC0, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90));

    private static readonly Pen Rim = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(0xF2, 0, 0, 0))), 1));

    /// <summary>One dark pixel line each way every three pixels, tiled.</summary>
    private static readonly Brush PixelGrid = Frozen(new DrawingBrush(new GeometryDrawing(
        Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0))), null,
        new GeometryGroup
        {
            Children = { new RectangleGeometry(new Rect(0, 0, 3, 1)), new RectangleGeometry(new Rect(0, 0, 1, 3)) },
        }))
    {
        TileMode = TileMode.Tile,
        Viewport = new Rect(0, 0, 3, 3),
        ViewportUnits = BrushMappingMode.Absolute,
        Viewbox = new Rect(0, 0, 3, 3),
        ViewboxUnits = BrushMappingMode.Absolute,
    });

    private readonly bool _pixels;
    private readonly double _cell;

    internal VirtualDeckLcdGlass(bool pixels, double cell)
    {
        _pixels = pixels;
        _cell = cell;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var area = new Rect(0, 0, w, h);
        if (_pixels) drawing.DrawRectangle(PixelGrid, null, area);
        drawing.DrawRectangle(Recess, null, new Rect(0, 0, w, Math.Min(h, Math.Max(2, _cell * .05))));
        drawing.DrawRectangle(Sheen, null, area);
        double radius = VirtualDeckStyle.LcdCorner(_cell);
        drawing.DrawRoundedRectangle(null, Rim, new Rect(.5, .5, Math.Max(0, w - 1), Math.Max(0, h - 1)), radius, radius);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
