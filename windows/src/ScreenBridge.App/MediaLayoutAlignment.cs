namespace ScreenBridge.App;

internal static class MediaLayoutAlignment
{
    internal static (Vector Offset, double? X, double? Y) Snap(
        Rect moving, Size canvas, IReadOnlyList<Rect> targets, double tolerance)
    {
        (double dx, double? x) = SnapAxis(moving.Left, moving.Width, canvas.Width,
            targets.Select(rect => (rect.Left, rect.Width)), tolerance);
        (double dy, double? y) = SnapAxis(moving.Top, moving.Height, canvas.Height,
            targets.Select(rect => (rect.Top, rect.Height)), tolerance);
        return (new Vector(dx, dy), x, y);
    }

    private static (double Offset, double? Guide) SnapAxis(
        double start, double length, double extent,
        IEnumerable<(double Start, double Length)> targets, double tolerance)
    {
        double offset = 0;
        double? guide = null;
        double distance = tolerance;
        void Consider(double anchor, double target)
        {
            double delta = target - anchor;
            double gap = Math.Abs(delta);
            if (gap <= tolerance && (guide == null || gap < distance))
            {
                offset = delta;
                guide = target;
                distance = gap;
            }
        }

        double middle = start + length / 2;
        double end = start + length;
        Consider(middle, extent / 2);
        Consider(start, 0);
        Consider(end, extent);
        foreach ((double targetStart, double targetLength) in targets)
        {
            foreach (double target in new[] { targetStart, targetStart + targetLength / 2,
                targetStart + targetLength })
            {
                Consider(middle, target);
                Consider(start, target);
                Consider(end, target);
            }
        }
        return (offset, guide);
    }
}
