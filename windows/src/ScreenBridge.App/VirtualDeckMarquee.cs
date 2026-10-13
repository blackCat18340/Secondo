using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ScreenBridge.App;

/// <summary>
/// One line of text that scrolls when it is too long to fit.
/// </summary>
/// <remarks>
/// A track name was trimmed with an ellipsis, which keeps it inside the key
/// and throws away the end — on a now-playing key the end is usually the part
/// worth reading, and a list of featured artists is nothing but ends. This
/// shows the whole line instead: it waits, travels, waits at the far end, and
/// comes back.
///
/// The clip is what keeps the key's bounds whatever the text does. Nothing
/// animates unless the text actually overflows, so a short title costs no
/// frames at all.
/// </remarks>
internal sealed class VirtualDeckMarquee : Decorator
{
    private readonly TextBlock _line;
    private readonly TranslateTransform _shift = new();
    private readonly bool _centered;

    internal VirtualDeckMarquee(
        string text,
        double size,
        FontWeight weight,
        Brush brush,
        bool centered = false)
    {
        _centered = centered;
        _line = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            Foreground = brush,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalAlignment = HorizontalAlignment.Left,
            RenderTransform = _shift,
        };
        Child = _line;
        ClipToBounds = true;
        SizeChanged += (_, _) => Restart();
        Loaded += (_, _) => Restart();
        Unloaded += (_, _) => _shift.BeginAnimation(
            TranslateTransform.XProperty,
            null);
    }

    private void Restart()
    {
        _shift.BeginAnimation(TranslateTransform.XProperty, null);
        _line.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double needed = _line.DesiredSize.Width;
        if (ActualWidth <= 0 || needed <= ActualWidth + 0.5)
        {
            _shift.X = _centered ? Math.Max(0, (ActualWidth - needed) / 2) : 0;
            return;
        }

        double travel = needed - ActualWidth;

        // A steady reading speed rather than a fixed duration: a long title
        // should take longer, not move faster.
        var moving = TimeSpan.FromSeconds(Math.Max(1.5, travel / 40));
        var rest = TimeSpan.FromSeconds(1.2);
        var run = new DoubleAnimationUsingKeyFrames
        {
            RepeatBehavior = RepeatBehavior.Forever,
        };
        run.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        run.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(rest)));
        run.KeyFrames.Add(new LinearDoubleKeyFrame(-travel, KeyTime.FromTimeSpan(rest + moving)));
        run.KeyFrames.Add(new LinearDoubleKeyFrame(-travel, KeyTime.FromTimeSpan(rest + moving + rest)));
        _shift.BeginAnimation(TranslateTransform.XProperty, run);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _line.Measure(new Size(double.PositiveInfinity, constraint.Height));
        return new Size(double.IsPositiveInfinity(constraint.Width) ? _line.DesiredSize.Width
            : Math.Min(constraint.Width, _line.DesiredSize.Width), _line.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        _line.Arrange(new Rect(0, 0, Math.Max(arrangeSize.Width, _line.DesiredSize.Width), arrangeSize.Height));
        return arrangeSize;
    }
}
