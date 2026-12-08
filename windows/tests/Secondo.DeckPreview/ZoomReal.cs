using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Secondo.App;
using Secondo.Protocol;

namespace Secondo.DeckPreview;

internal static partial class Program
{
    private static void AuditRealSize(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var lines = new List<string>();
        void Say(string line) { lines.Add(line); Console.WriteLine(line); }
        string Num(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

        static void Settle()
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(320);
            while (DateTime.UtcNow < until) { Pump(); System.Threading.Thread.Sleep(10); }
        }

        static void Shot(Window window, string path)
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(window);
            int width = (int)Math.Round(window.ActualWidth * dpi.DpiScaleX);
            int height = (int)Math.Round(window.ActualHeight * dpi.DpiScaleY);
            using var screen = new System.Drawing.Bitmap(width, height);
            using (System.Drawing.Graphics canvas = System.Drawing.Graphics.FromImage(screen))
            {
                canvas.CopyFromScreen(
                    (int)Math.Round(window.Left * dpi.DpiScaleX),
                    (int)Math.Round(window.Top * dpi.DpiScaleY),
                    0, 0, new System.Drawing.Size(width, height));
            }
            screen.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine("   " + path);
        }

        foreach (double windowWidth in new double[] { 1377 })
        {
            foreach (bool framed in new[] { true, false })
            {
                var layout = new VirtualDeckLayout { Columns = 8, Rows = 3,
                    Pages = [new VirtualDeckPage { Name = "Main" }] };
                var editor = new VirtualDeckEditor(layout, "Samsung SM-A715F", 2400, 1080)
                {
                    Width = windowWidth,
                    Height = 833,
                    ShowInTaskbar = false, Left = 0, Top = 0,
                };
                editor.Show();
                Pump();

                var frame = (Border)editor.FindName("DevicePreviewFrame");
                var viewport = (Grid)editor.FindName("CanvasViewport");
                var phone = (CheckBox)editor.FindName("PhoneFrameCheckBox");
                var applyZoom = typeof(VirtualDeckEditor).GetMethod("ApplyZoom", flags)!;
                var panBy = typeof(VirtualDeckEditor).GetMethod("PanBy", flags)!;

                phone.IsChecked = framed;
                Pump();
                applyZoom.Invoke(editor, [1.33, new Point(frame.ActualWidth / 2, frame.ActualHeight / 2)]);
                Pump();
                Settle();
                Shot(editor, Path.Combine(output,
                    $"{Num(windowWidth)}-{(framed ? "framed" : "bare")}-resting.png"));

                Rect deck = frame.TransformToVisual(viewport).TransformBounds(
                    new Rect(0, 0, frame.ActualWidth, frame.ActualHeight));
                Say($"window {Num(windowWidth)}, phone frame {(framed ? "on " : "off")}, 133%");
                Say($"   bench {Num(viewport.ActualWidth)}, deck {Num(frame.Width)} -> drawn {Num(deck.Width)}");
                Say($"   gutters {frame.Margin.Left}/{frame.Margin.Right}"
                    + $"   deck sits x {Num(deck.X)} .. {Num(deck.Right)}");
                Say($"   blank left {Num(Math.Max(0, deck.X))}, cut left {Num(Math.Max(0, -deck.X))}, "
                    + $"cut right {Num(Math.Max(0, deck.Right - viewport.ActualWidth))}, "
                    + $"blank right {Num(Math.Max(0, viewport.ActualWidth - deck.Right))}");

                panBy.Invoke(editor, [new Vector(-4000, 0)]);
                Pump();
                Rect after = frame.TransformToVisual(viewport).TransformBounds(
                    new Rect(0, 0, frame.ActualWidth, frame.ActualHeight));
                Say($"   dragged hard left: x {Num(after.X)} .. {Num(after.Right)}"
                    + $"  (blank left {Num(Math.Max(0, after.X))}, "
                    + $"blank right {Num(Math.Max(0, viewport.ActualWidth - after.Right))})");
                bool bad = after.Width >= viewport.ActualWidth
                    ? after.X > 1 || after.Right < viewport.ActualWidth - 1
                    : after.X < -1 || after.Right > viewport.ActualWidth + 1;
                Say(bad ? "   BUG the drag left blank beside the deck, or cut it" : "   drag is bounded correctly");

                Settle();
                Rect late = frame.TransformToVisual(viewport).TransformBounds(
                    new Rect(0, 0, frame.ActualWidth, frame.ActualHeight));
                Say($"   after it settles: x {Num(late.X)} .. {Num(late.Right)}"
                    + $"  (blank left {Num(Math.Max(0, late.X))}, "
                    + $"blank right {Num(Math.Max(0, viewport.ActualWidth - late.Right))})");
                Say(Math.Abs(late.X - after.X) < 1
                    ? "   it stayed where the drag left it"
                    : $"   BUG it slid {Num(Math.Abs(late.X - after.X))}px after the drag, "
                        + "past the bound the drag was held to");
                Shot(editor, Path.Combine(output,
                    $"{Num(windowWidth)}-{(framed ? "framed" : "bare")}-dragged.png"));
                Say("");
                editor.Close();
                Pump();
            }
        }
        File.WriteAllLines(Path.Combine(output, "zoom-real.txt"), lines);
    }
}
