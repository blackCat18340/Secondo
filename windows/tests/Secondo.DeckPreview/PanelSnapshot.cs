using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Secondo.App;
using Secondo.Protocol;

namespace Secondo.DeckPreview;

internal static partial class Program
{
    /// <summary>
    /// The user's media panel drawn the editor's way (widgets through Placed(),
    /// glow and all) on the A71's grid: 411x914 dp at 2.625, so it lines up
    /// pixel for pixel with an adb screencap of the phone. Reads the settings only.
    /// </summary>
    private static void RenderPanelSnapshot(string output)
    {
        MediaLayout layout = new MediaPanelSettingsStore().LoadAll()[0].Layout;
        const double ratio = 2.625;
        double w = 1080 / ratio, h = 2400 / ratio;
        var canvas = new Canvas { Width = w, Height = h, Background = Brushes.Black, ClipToBounds = true };
        foreach (MediaLayer layer in layout.Layers)
        {
            var source = new BitmapImage(new Uri(layer.Path));
            double width = layer.Cover ? w : layer.Width * w;
            double height = layer.Cover ? h : width * source.PixelHeight / source.PixelWidth;
            var image = new Image
            {
                Source = source, Width = width, Height = height,
                Stretch = layer.Cover ? Stretch.UniformToFill : Stretch.Uniform,
                Opacity = layer.Opacity,
                RenderTransformOrigin = new Point(.5, .5),
                RenderTransform = new RotateTransform(layer.Rotation),
            };
            Canvas.SetLeft(image, layer.Cover ? 0 : layer.CenterX * w - width / 2);
            Canvas.SetTop(image, layer.Cover ? 0 : layer.CenterY * h - height / 2);
            canvas.Children.Add(image);
        }
        // What the phone showed when it was captured.
        var metrics = new Dictionary<string, double>
        {
            ["cpu.usage"] = 23, ["cpu.temperature"] = 51, ["gpu.usage"] = 6, ["gpu.temperature"] = 38,
            ["memory.usage"] = 43, ["network.download"] = .4,
        };
        double[] flat = Enumerable.Repeat(.4, 60).ToArray();
        foreach (MediaWidget widget in layout.Widgets)
        {
            Rect box = MediaWidgetGeometry.Frame(widget, new Size(w, h));
            var preview = new MediaWidgetPreview(widget, metrics, widget.Kind == "chart" ? flat : [])
            {
                Width = box.Width, Height = box.Height,
            };
            FrameworkElement placed = preview.Placed();
            Canvas.SetLeft(placed, box.X);
            Canvas.SetTop(placed, box.Y);
            canvas.Children.Add(placed);
        }
        canvas.Measure(new Size(w, h));
        canvas.Arrange(new Rect(0, 0, w, h));
        canvas.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1080, 2400, 96 * ratio, 96 * ratio, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using FileStream file = File.Create(output);
        encoder.Save(file);
        Console.WriteLine($"{output}  1080x2400");
    }
}
