namespace Secondo.App;

/// <summary>
/// A media widget's glow, computed here and in the receiver
/// (<c>glowAlpha</c> in mobile/lib/ui/media_widget.dart) by the same steps, so
/// a panel glows the same on both. WPF's shadow effect and the phone's blur
/// filter each blur their own way and never quite agreed.
/// </summary>
/// <remarks>
/// The drawing's coverage is sampled on a grid of <see cref="Cells"/> across
/// the panel's short edge and blurred there: a tight glow on the strokes, then
/// a wide one cast by the drawing wearing it, then a wide one cast by all of
/// that, stacked under the drawing. A change here needs the same change there,
/// and the shared check in both test suites.
/// </remarks>
internal static class MediaGlow
{
    /// <summary>Grid cells across the panel's short edge.</summary>
    internal const double Cells = 400;

    /// <summary>How far past a widget its glow can reach, as a share of the short edge.</summary>
    internal const double Reach = .2;

    /// <summary>Blur sigmas as shares of the short edge.</summary>
    internal const double Tight = .00667, Wide = .02667;

    /// <summary>
    /// The glow's coverage, one byte a cell, from the drawing's coverage on
    /// the same grid. <paramref name="strength"/> is the widget's glow, 0 to 1.
    /// </summary>
    internal static byte[] Alpha(byte[] mask, int width, int height, double strength,
        double tight = Tight * Cells, double wide = Wide * Cells)
    {
        var drawing = new double[mask.Length];
        for (int i = 0; i < mask.Length; i++) drawing[i] = mask[i] / 255.0;
        double[] tightGlow = Scale(Blur(drawing, width, height, tight), strength);
        double[] worn = Over(drawing, tightGlow);
        double[] wideGlow = Scale(Blur(worn, width, height, wide), strength);
        double[] outerGlow = Scale(Blur(Over(worn, wideGlow), width, height, wide), strength);
        double[] glow = Over(tightGlow, Over(wideGlow, outerGlow));
        var result = new byte[glow.Length];
        for (int i = 0; i < glow.Length; i++)
            result[i] = (byte)Math.Round(Math.Clamp(glow[i], 0, 1) * 255, MidpointRounding.AwayFromZero);
        return result;
    }

    /// <summary>Source-over of coverages: <paramref name="top"/> laid on <paramref name="bottom"/>.</summary>
    private static double[] Over(double[] top, double[] bottom)
    {
        var result = new double[top.Length];
        for (int i = 0; i < top.Length; i++) result[i] = top[i] + bottom[i] * (1 - top[i]);
        return result;
    }

    private static double[] Scale(double[] values, double factor)
    {
        var result = new double[values.Length];
        for (int i = 0; i < values.Length; i++) result[i] = factor * values[i];
        return result;
    }

    /// <summary>
    /// A Gaussian of <paramref name="sigma"/> made of three box blurs, across
    /// then down each time, with nothing past the edges. Running sums keep the
    /// cost the same however wide the glow, which the phone needs.
    /// </summary>
    private static double[] Blur(double[] source, int width, int height, double sigma)
    {
        double ideal = Math.Sqrt(12 * sigma * sigma / 3 + 1);
        int lower = (int)Math.Floor(ideal);
        if (lower % 2 == 0) lower--;
        double split = (12 * sigma * sigma - 3 * lower * lower - 12 * lower - 9) / (double)(-4 * lower - 4);
        int smaller = (int)Math.Floor(split + 0.5);
        double[] current = source;
        for (int pass = 0; pass < 3; pass++)
        {
            int r = (pass < smaller ? lower : lower + 2) / 2;
            var across = new double[source.Length];
            for (int y = 0; y < height; y++) Box(current, across, y * width, 1, width, r);
            var down = new double[source.Length];
            for (int x = 0; x < width; x++) Box(across, down, x, width, height, r);
            current = down;
        }
        return current;
    }

    /// <summary>The mean over 2r + 1 cells along one row or column, as a running sum.</summary>
    private static void Box(double[] source, double[] result, int start, int step, int count, int r)
    {
        double sum = 0;
        for (int i = 0; i <= Math.Min(r, count - 1); i++) sum += source[start + i * step];
        for (int x = 0; x < count; x++)
        {
            result[start + x * step] = sum / (2 * r + 1);
            if (x + r + 1 < count) sum += source[start + (x + r + 1) * step];
            if (x - r >= 0) sum -= source[start + (x - r) * step];
        }
    }
}
