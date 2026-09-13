using System.Windows.Media.Effects;

namespace ScreenBridge.App;

internal static class ModalBlur
{
    private const double BlurRadius = 9;

    internal static bool? ShowDialog(Window dialog, UIElement background)
    {
        Effect? previous = background.Effect;
        background.Effect = new BlurEffect
        {
            Radius = BlurRadius,
            KernelType = KernelType.Gaussian,
            RenderingBias = RenderingBias.Performance,
        };
        try
        {
            return dialog.ShowDialog();
        }
        finally
        {
            background.Effect = previous;
        }
    }
}
