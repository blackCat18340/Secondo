using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenBridge.App;
using ScreenBridge.Host.SmartHome;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    // Bounds alone cannot detect a WPF layout clip: they still describe the
    // complete frame after part of its content has already been cut away.
    // Probe the keys' actual hit regions after panning them into the viewport.
    private static void CheckZoomClipping(string output)
    {
        Directory.CreateDirectory(output);
        SmartHome.SeedForPreview([]);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var results = new List<string>();
        int failures = 0;

        foreach (bool framed in new[] { true, false })
        {
            var page = new VirtualDeckPage { Name = "Main" };
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 8; column++)
                    page.Buttons.Add(new VirtualDeckButton
                    {
                        Column = column, Row = row,
                        Title = $"{column + 1}, {row + 1}", ShowTitle = true,
                        Icon = "folder", Action = "hotkey", Value = "CTRL+C",
                    });
            var layout = new VirtualDeckLayout { Columns = 8, Rows = 3, Pages = [page] };
            var editor = new VirtualDeckEditor(layout, "Zoom review", 2400, 1080,
                new VirtualDeckStorage(Path.Combine(output, "storage")))
            {
                Width = 1377, Height = 833, ShowInTaskbar = false,
                ShowActivated = false, Left = -8000, Top = -8000,
            };
            editor.Show();
            Pump();
            var frame = (Border)editor.FindName("DevicePreviewFrame");
            var viewport = (Grid)editor.FindName("CanvasViewport");
            var canvas = (Canvas)editor.FindName("DeckCanvas");
            ((CheckBox)editor.FindName("PhoneFrameCheckBox")).IsChecked = framed;
            Pump();

            void Invoke(string method, params object[] arguments) =>
                typeof(VirtualDeckEditor).GetMethod(method, flags)!.Invoke(editor, arguments);

            void Settle()
            {
                DateTime until = DateTime.UtcNow.AddMilliseconds(180);
                while (DateTime.UtcNow < until) { Pump(); Thread.Sleep(10); }
            }

            void Check(string state)
            {
                int sampled = 0, missing = 0;
                foreach (Border key in canvas.Children.OfType<Border>().Where(key => key.Tag is VirtualDeckButton))
                {
                    foreach (Point local in new[]
                    {
                        new Point(key.ActualWidth * .15, key.ActualHeight * .5),
                        new Point(key.ActualWidth * .5, key.ActualHeight * .15),
                        new Point(key.ActualWidth * .5, key.ActualHeight * .5),
                        new Point(key.ActualWidth * .5, key.ActualHeight * .85),
                        new Point(key.ActualWidth * .85, key.ActualHeight * .5),
                    })
                    {
                        Point point = key.TranslatePoint(local, viewport);
                        if (point.X < 2 || point.Y < 2 || point.X > viewport.ActualWidth - 2
                            || point.Y > viewport.ActualHeight - 2) continue;
                        sampled++;
                        DependencyObject? hit = viewport.InputHitTest(point) as DependencyObject;
                        while (hit != null && !ReferenceEquals(hit, key))
                            hit = VisualTreeHelper.GetParent(hit);
                        if (hit == null) missing++;
                    }
                }
                bool passed = sampled > 0 && missing == 0;
                if (!passed) failures++;
                string line = $"{(passed ? "PASS" : "FAIL")} {(framed ? "framed" : "bare")} {state}: "
                    + $"{sampled} visible key points, {missing} clipped or unreachable";
                results.Add(line);
                Console.WriteLine(line);

                Rect bounds = frame.TransformToVisual(viewport).TransformBounds(
                    new Rect(0, 0, frame.ActualWidth, frame.ActualHeight));
                static bool Within(double start, double end, double available) =>
                    end - start >= available ? start <= 1 && end >= available - 1
                        : start >= -1 && end <= available + 1;
                bool bounded = Within(bounds.Left, bounds.Right, viewport.ActualWidth)
                    && Within(bounds.Top, bounds.Bottom, viewport.ActualHeight);
                if (!bounded) failures++;
                line = $"{(bounded ? "PASS" : "FAIL")} {(framed ? "framed" : "bare")} {state}: camera stays within deck edges";
                results.Add(line);
                Console.WriteLine(line);
            }

            try
            {
                foreach (double zoom in new[] { 1.33, 2.0, .6 })
                {
                    Invoke("ResetZoom_Click", editor,
                        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Pump();
                    Invoke("ApplyZoom", zoom, new Point(frame.ActualWidth / 2, frame.ActualHeight / 2));
                    Settle();
                    foreach ((string direction, Vector movement) in new[]
                    {
                        ("left", new Vector(-4000, 0)),
                        ("right", new Vector(8000, 0)),
                        ("up", new Vector(0, -4000)),
                        ("down", new Vector(0, 8000)),
                    })
                    {
                        Invoke("PanBy", movement);
                        Pump();
                        Check($"{zoom:P0} pan {direction}");
                        if (zoom == 1.33 && direction is "left" or "right")
                        {
                            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(editor.ActualWidth),
                                (int)Math.Ceiling(editor.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                            bitmap.Render(editor);
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(bitmap));
                            using FileStream image = File.Create(Path.Combine(output,
                                $"{(framed ? "framed" : "bare")}-{direction}.png"));
                            encoder.Save(image);
                        }
                    }
                }

                Invoke("ApplyZoom", 1.33, new Point(frame.ActualWidth / 2, frame.ActualHeight / 2));
                Pump();
                Invoke("PanBy", new Vector(-4000, -4000));
                Pump();
                foreach (double width in new[] { 1050.0, 1680.0 })
                {
                    editor.Width = width;
                    Pump();
                    Check($"133% after resizing window to {width}");
                }
            }
            finally { editor.Close(); Pump(); }
        }
        File.WriteAllLines(Path.Combine(output, "result.txt"), results);
        if (failures > 0) throw new InvalidOperationException($"{failures} zoom clipping checks failed.");
    }
}
