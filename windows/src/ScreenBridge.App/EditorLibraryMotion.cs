using System.Windows.Media.Animation;

namespace ScreenBridge.App;

/// <summary>One interruptible motion for the library and its edge handle.</summary>
internal sealed class EditorLibraryMotion(Border library, TranslateTransform handle)
{
    internal const double OpenWidth = 292;
    private Storyboard? _running;

    internal void SetOpen(bool open, bool animate)
    {
        double from = library.ActualWidth;
        double handleFrom = handle.X;
        Stop();
        double target = open ? OpenWidth : 0;
        library.Width = target;
        handle.X = target;
        if (!animate || !SystemParameters.ClientAreaAnimation) return;

        var motion = new Storyboard { FillBehavior = FillBehavior.Stop };
        Animate(library, FrameworkElement.WidthProperty, from, target);
        Animate(handle, TranslateTransform.XProperty, handleFrom, target);
        _running = motion;
        motion.Completed += (_, _) =>
        {
            if (ReferenceEquals(_running, motion)) Stop();
        };
        motion.Begin(library, HandoffBehavior.SnapshotAndReplace, isControllable: true);

        void Animate(DependencyObject owner, DependencyProperty property, double start, double end)
        {
            var animation = new DoubleAnimation(start, end, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(animation, owner);
            Storyboard.SetTargetProperty(animation, new PropertyPath(property));
            motion.Children.Add(animation);
        }
    }

    internal void Stop()
    {
        _running?.Remove(library);
        _running = null;
    }
}
