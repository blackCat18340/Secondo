namespace Secondo.App;

internal static class MediaGlow
{
    internal const double Cells = 400;

    internal const double Reach = .2;

    internal const double Tight = .00667, Wide = .02667;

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
