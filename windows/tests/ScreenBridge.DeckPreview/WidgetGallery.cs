using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    /// <summary>
    /// The editor's drawing of every widget kind in every look, laid out like
    /// mobile/test/widget_gallery_test.dart so the two can be compared.
    /// </summary>
    private static void RenderWidgetGallery(string output)
    {
        Directory.CreateDirectory(output);
        var metrics = new Dictionary<string, double>
        {
            ["gpu.usage"] = 73, ["gpu.temperature"] = 67, ["memory.usage"] = 58, ["cpu.usage"] = 42,
        };
        double[] history = [20, 26, 25, 49, 43, 70, 55, 76, 66, 58, 61, 73, 68, 42, 47, 55];
        static MediaWidget Widget(string kind, string metric, string look, string secondary = "") => new()
        {
            Kind = kind,
            Metric = metric,
            SecondaryMetric = secondary,
            Title = metric switch
            {
                "gpu.usage" => "GPU", "gpu.temperature" => "GPU temp", "memory.usage" => "Memory", _ => "CPU",
            },
            SecondaryTitle = secondary.Length == 0 ? string.Empty : "CPU",
            Color = "#f2a93b",
            SecondaryColor = "#ededed",
            TrackColor = string.Empty,
            TextColor = "#ededed",
            ShowBorder = false,
            ShowTitle = true,
            ShowLegend = true,
            StrokeWidth = kind switch { "ring" => .06, "dual-ring" or "arc" => .04, "bar" => .10, "chart" => 3.0 / 180, _ => .06 },
            InnerStrokeWidth = 5.0 / 150,
            Text = kind == "text" ? "ScreenBridge" : string.Empty,
            Style = new MediaWidgetStyle
            {
                Look = look,
                Alignment = kind is "ring" or "dual-ring" or "arc" ? "center" : "left",
                CenterMetric = kind == "dual-ring" ? "gpu.temperature" : string.Empty,
                CenterLabel = kind == "dual-ring" ? "GPU temp" : string.Empty,
            }.Normalized(kind),
        };
        const double w = 432;
        foreach (string look in MediaWidgetStyle.Looks)
        {
            var cells = new (MediaWidget Widget, double Height)[]
            {
                (Widget("ring", "gpu.usage", look), w),
                (Widget("dual-ring", "gpu.usage", look, "cpu.usage"), w),
                (Widget("arc", "gpu.temperature", look), w * 105 / 200),
                (Widget("value", "cpu.usage", look), w * .25),
                (Widget("bar", "memory.usage", look), w * .28),
                (Widget("chart", "cpu.usage", look), w * .5),
                (Widget("text", string.Empty, look), w * .16),
            };
            var panel = new WrapPanel { Margin = new Thickness(72, 72, 0, 72) };
            foreach ((MediaWidget widget, double height) in cells)
            {
                // A value widget's box is fitted to its reading the way the
                // editor fits it; the outline shows that box.
                bool fitted = widget.Kind == "value";
                double width = fitted ? height * MediaWidgetPreview.ValueWidthRatio(widget) : w;
                var preview = new MediaWidgetPreview(widget, metrics, history) { Width = width, Height = height };
                panel.Children.Add(new Border
                {
                    Width = w, Height = height, Margin = new Thickness(0, 0, 72, 64), VerticalAlignment = VerticalAlignment.Top,
                    Child = new Border
                    {
                        Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left,
                        BorderBrush = fitted ? new SolidColorBrush(Color.FromArgb(120, 90, 160, 255)) : null,
                        BorderThickness = new Thickness(fitted ? 1 : 0),
                        Child = preview,
                    },
                });
            }
            var root = new Border
            {
                Width = 1080, Height = 1500,
                Background = new SolidColorBrush(Color.FromRgb(0x0b, 0x0b, 0x0c)),
                Child = panel,
            };
            root.Measure(new Size(1080, 1500));
            root.Arrange(new Rect(0, 0, 1080, 1500));
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap(1080, 1500, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream file = File.Create(Path.Combine(output, $"wpf-{look}.png"));
            encoder.Save(file);
        }
        Console.WriteLine($"{output}: wpf-*.png for {MediaWidgetStyle.Looks.Length} looks");
    }
}
