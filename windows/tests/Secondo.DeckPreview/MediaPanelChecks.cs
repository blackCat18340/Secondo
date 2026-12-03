using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Secondo.App;

namespace Secondo.DeckPreview;

internal static partial class Program
{
    /// <summary>
    /// Adding a media panel and leaving it, and how a panel's layout is told
    /// apart from the saved layout it was loaded from. Nothing here saves, so
    /// a run cannot touch the user's panels.
    /// </summary>
    private static int CheckMediaPanels()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        int checks = 0;
        int failures = 0;

        void Check(string what, bool ok, string detail = "")
        {
            checks++;
            if (!ok) failures++;
            Console.WriteLine("  {0}  {1}{2}", ok ? "PASS" : "FAIL", what,
                ok || detail.Length == 0 ? string.Empty : "   <- " + detail);
        }

        var layout = new MediaLayout
        {
            Layers = [new MediaLayer { Path = @"C:\media\a.png", Width = 0.4 }],
        };
        Check("a copy of a saved layout matches it, whatever it is named",
            layout.SameContent(layout with { LayoutId = "saved" }));
        Check("a turned copy no longer matches",
            !layout.SameContent(layout with { Orientation = "landscape" }));
        Check("a moved layer no longer matches",
            !layout.SameContent(layout with
            {
                Layers = [layout.Layers[0] with { CenterX = 0.2 }],
            }));

        // The store is the harness's throwaway file for this run.
        var widgets = new MediaLayout
        {
            Orientation = "landscape",
            BackgroundColor = "#204060",
            Widgets = [new MediaWidget()],
        };
        SavedMediaLayout saved = new MediaLayoutStore().Save(null, "Desk clock", widgets);
        var editor = new MediaLayoutEditor(
            new MediaLibraryStore(), saved.Layout with { LayoutId = saved.Id }, 1080, 2400)
        {
            Left = -4000, Top = -4000, ShowInTaskbar = false,
        };
        try
        {
            editor.Show(); Pump();
            // What picking a background colour does, without the mouse.
            var picker = (EditorColorPicker)editor.FindName("PanelBackgroundPicker");
            var differs = (System.Windows.Controls.TextBlock)editor.FindName("DirtyText");
            void Pick(int color)
            {
                picker.UpdateColor(color);
                typeof(MediaLayoutEditor).GetMethod("PanelBackground_Changed", Hidden)!
                    .Invoke(editor, [null, EventArgs.Empty]);
                typeof(MediaLayoutEditor).GetMethod("Render", Hidden, Type.EmptyTypes)!.Invoke(editor, null);
                Pump();
            }
            Pick(0x204060);
            Check("picking the colour it already has is not a change",
                differs.Text.Length == 0, differs.Text);
            Pick(0x112233);
            Check("a real change shows it differs from the saved layout",
                differs.Text.Length > 0);
            Pick(0x204060);
            Check("changing it back is no change at all", differs.Text.Length == 0, differs.Text);
            // With nothing changed there is nothing to confirm; a prompt here
            // would hang the run, so a failure above skips the rest.
            if (differs.Text.Length > 0) return failures + 1;
            typeof(MediaLayoutEditor).GetMethod("StartBlankLayout", Hidden)!.Invoke(editor, null);
            Pump();
            var blank = (MediaLayout)typeof(MediaLayoutEditor)
                .GetMethod("Current", Hidden)!.Invoke(editor, null)!;
            Check("a new layout starts empty, on black, and unnamed",
                blank.IsEmpty && blank.BackgroundColor == "#000000" && blank.LayoutId.Length == 0,
                $"{blank.Widgets.Count} widgets, {blank.BackgroundColor}, '{blank.LayoutId}'");
            Check("a new layout keeps the panel's orientation", blank.Orientation == "landscape");
        }
        finally
        {
            editor.Close(); Pump();
        }

        // A panel saved after editing a saved layout keeps the layout's id but
        // not its content. Opening it again must show the panel, not the layout.
        MediaLayout edited = saved.Layout with { LayoutId = saved.Id, BackgroundColor = "#112233" };
        var reopened = new MediaLayoutEditor(new MediaLibraryStore(), edited, 1080, 2400)
        {
            Left = -4000, Top = -4000, ShowInTaskbar = false,
        };
        try
        {
            reopened.Show();
            for (int pass = 0; pass < 5; pass++) Pump();
            var shown = (MediaLayout)typeof(MediaLayoutEditor)
                .GetMethod("Current", Hidden)!.Invoke(reopened, null)!;
            Check("reopening a saved panel shows what was saved, not the saved layout",
                shown.BackgroundColor == edited.BackgroundColor, shown.BackgroundColor);
            Check("and says it differs from the saved layout",
                ((System.Windows.Controls.TextBlock)reopened.FindName("DirtyText")).Text.Length > 0);
        }
        finally
        {
            reopened.Close(); Pump();
        }

        // The live path: a widget picked on the canvas, then the glow slider moved.
        var glowing = new MediaLayoutEditor(new MediaLibraryStore(),
            new MediaLayout { Widgets = [new MediaWidget { Kind = "ring", Metric = "gpu.usage" }] }, 1080, 2400)
        {
            Left = -4000, Top = -4000, ShowInTaskbar = false,
        };
        try
        {
            glowing.Show(); Pump();
            var widgetList = (List<MediaWidget>)typeof(MediaLayoutEditor)
                .GetField("_widgets", Hidden)!.GetValue(glowing)!;
            typeof(MediaLayoutEditor).GetMethod("SelectOnlyWidget", Hidden)!.Invoke(glowing, [widgetList[0]]);
            Func<Secondo.Protocol.MediaWidgetStyle, Secondo.Protocol.MediaWidgetStyle> brighter = style => style with { Glow = 1 };
            typeof(MediaLayoutEditor).GetMethod("ChangeWidgetStyle", Hidden)!.Invoke(glowing, [brighter, false]);
            Pump();
            var layer = (System.Windows.Controls.Canvas)glowing.FindName("LayerCanvas");
            var drawn = layer.Children.OfType<MediaWidgetPreview>().FirstOrDefault();
            var drawnWidget = (MediaWidget?)typeof(MediaWidgetPreview).GetField("_widget", Hidden)?.GetValue(drawn);
            Check("moving the glow slider keeps the glow on the widget", widgetList[0].Style.Glow == 1,
                widgetList[0].Style.Glow.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Check("and the canvas draws it straight away", drawnWidget?.Style.Glow == 1,
                drawn == null ? "no widget drawn" : $"drawn with glow {drawnWidget?.Style.Glow}");
        }
        finally
        {
            glowing.Close(); Pump();
        }

        // The line-thickness slider thickens each look's main line, as the
        // receiver's painter does (mobile/test/media_stroke_test.dart).
        {
            int Inked(string kind, string look, double stroke)
            {
                var preview = new MediaWidgetPreview(new MediaWidget
                {
                    Kind = kind, StrokeWidth = stroke, ShowTitle = false,
                    Style = new Secondo.Protocol.MediaWidgetStyle { Look = look }.Normalized(kind),
                }, new Dictionary<string, double> { ["cpu.usage"] = 100 }, [10, 90, 10, 90, 10, 90])
                { Width = 200, Height = 200 };
                preview.Measure(new System.Windows.Size(200, 200));
                preview.Arrange(new System.Windows.Rect(0, 0, 200, 200));
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(200, 200, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(preview);
                var pixels = new byte[200 * 200 * 4];
                bitmap.CopyPixels(pixels, 800, 0);
                return Enumerable.Range(0, 200 * 200).Count(i => pixels[i * 4 + 3] > 128);
            }
            string[] thinner = [.. from kind in new[] { "ring", "arc", "chart" }
                from look in Secondo.Protocol.MediaWidgetStyle.Looks
                let standard = MediaWidgetPreview.DefaultStroke(kind)
                where Inked(kind, look, standard * 2) <= Inked(kind, look, standard)
                select $"{kind} {look}"];
            Check("line thickness thickens the main line of every look", thinner.Length == 0,
                string.Join(", ", thinner));
        }

        // The same coverage and sigmas through the receiver's glowAlpha give
        // exactly these bytes (mobile/test/media_glow_test.dart).
        {
            var mask = new byte[24 * 24];
            for (int y = 0; y < 24; y++)
                for (int x = 0; x < 24; x++)
                    mask[y * 24 + x] = x is >= 8 and < 16 && y is >= 8 and < 16 ? (byte)255
                        : x is >= 7 and < 17 && y is >= 7 and < 17 ? (byte)128 : (byte)0;
            byte[] glow = MediaGlow.Alpha(mask, 24, 24, .6, 1, 2.5);
            int[] samples = [glow[12 * 24 + 12], glow[12 * 24 + 5], glow[12 * 24 + 2], glow[0], glow[20 * 24 + 20], glow[3 * 24 + 12]];
            Check("the glow is the receiver's to the byte",
                glow.Sum(b => b) == 31284 && samples.SequenceEqual([233, 77, 14, 0, 4, 28]),
                $"sum {glow.Sum(b => b)}, samples {string.Join(' ', samples)}");
        }

        // The presets the app ships: all there, each drawing on pictures that ship too.
        IReadOnlyList<SavedMediaLayout> presets = MediaLayoutPresets.All;
        string[] missing = presets.SelectMany(preset => preset.Layout.Layers
                .Where(layer => !layer.Path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                .Select(layer => System.IO.Path.Combine(MediaLayoutPresets.Folder, layer.Path))
                .Append(MediaLayoutPresets.Thumbnail(preset)))
            .Where(file => !System.IO.File.Exists(file)).ToArray();
        Check("the twenty preset layouts ship with their pictures", presets.Count == 20 && missing.Length == 0,
            $"{presets.Count} presets, missing {string.Join(", ", missing.Take(3))}");
        var picking = new MediaLayoutEditor(new MediaLibraryStore(), new MediaLayout(), 1080, 2400)
        {
            Left = -4000, Top = -4000, ShowInTaskbar = false,
        };
        try
        {
            picking.Show(); Pump();
            typeof(MediaLayoutEditor).GetMethod("ShowPresets", Hidden)!.Invoke(picking, null);
            Pump();
            var tiles = (System.Windows.Controls.WrapPanel)picking.FindName("PresetPanel");
            Check("and the preset picker shows one tile each", tiles.Children.Count == presets.Count,
                tiles.Children.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        finally
        {
            picking.Close(); Pump();
        }

        // A landscape value saved before boxes hugged their text is fitted as it
        // opens, and keeps the edge its text is aligned to: here the right, at 0.9.
        var turned = new MediaLayoutEditor(new MediaLibraryStore(), new MediaLayout
        {
            Orientation = "landscape",
            Widgets = [new MediaWidget
            {
                Kind = "value", Width = 2, Height = 0.1, CenterX = 0.9 - 2 * 0.45 / 2,
                Style = new Secondo.Protocol.MediaWidgetStyle { Alignment = "right" },
            }],
        }, 1080, 2400) { Left = -4000, Top = -4000, ShowInTaskbar = false };
        try
        {
            turned.Show(); Pump();
            MediaWidget fitted = ((List<MediaWidget>)typeof(MediaLayoutEditor)
                .GetField("_widgets", Hidden)!.GetValue(turned)!)[0];
            double right = fitted.CenterX + fitted.Width * 0.45 / 2;
            Check("a landscape value fitted on opening keeps its right edge",
                fitted.Width < 1 && Math.Abs(right - 0.9) < 1e-6,
                right.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
        }
        finally
        {
            turned.Close(); Pump();
        }

        // Every installed font must reach its own file: WPF quietly swaps in
        // a default face when the family name does not match.
        var fonts = MediaFonts.All.Where(font => font.Category != MediaFonts.ImportedCategory).ToArray();
        string[] unresolved = fonts.Where(font =>
                !new System.Windows.Media.Typeface(font.Face, System.Windows.FontStyles.Normal,
                        System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal)
                    .TryGetGlyphTypeface(out System.Windows.Media.GlyphTypeface? glyphs)
                || !string.Equals(System.IO.Path.GetFullPath(glyphs.FontUri.LocalPath), System.IO.Path.GetFullPath(font.Path),
                    StringComparison.OrdinalIgnoreCase))
            .Select(font => font.Key).ToArray();
        Check("every installed font is found by its own name",
            fonts.Length >= 90 && unresolved.Length == 0,
            $"{fonts.Length} fonts; unresolved: {string.Join(", ", unresolved)}");

        var window = new MainWindow(true)
        {
            Left = -4000, Top = -4000, ShowInTaskbar = false, Width = 1200, Height = 800,
        };
        try
        {
            window.Show(); Pump();
            var panels = (List<MediaPanelPreference>)typeof(MainWindow)
                .GetField("_mediaPanelPreferences", Hidden)!.GetValue(window)!;
            var cards = (Dictionary<string, System.Windows.Controls.Button>)typeof(MainWindow)
                .GetField("_mediaPanelCardButtons", Hidden)!.GetValue(window)!;
            string? Draft() => (string?)typeof(MainWindow)
                .GetField("_mediaPanelDraftId", Hidden)!.GetValue(window);
            void Call(string name) => typeof(MainWindow)
                .GetMethod(name, Hidden)!.Invoke(window, null);
            string[] before = [.. panels.Select(panel => panel.Id)];

            Call("AddMediaPanel"); Pump();
            MediaPanelPreference added = panels[^1];
            Check("adding opens an unsaved panel with a card of its own",
                Draft() == added.Id && cards.Count == panels.Count,
                $"{cards.Count} cards for {panels.Count} panels");
            Check("a new panel never repeats a name",
                panels.Select(panel => panel.Name)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count() == panels.Count,
                string.Join(", ", panels.Select(panel => panel.Name)));

            Call("AddMediaPanel"); Pump();
            Check("adding again replaces the unsaved panel",
                panels.Count == before.Length + 1 && Draft() == panels[^1].Id
                    && panels.All(panel => panel.Id != added.Id));

            Call("CloseSettingsPanel"); Pump();
            Check("leaving an unsaved panel drops it and its card",
                panels.Select(panel => panel.Id).SequenceEqual(before)
                    && Draft() == null && cards.Count == panels.Count);

            // A plan made while the panel was empty, run after a layer was
            // saved: it must see the layer (and stop at the missing phone)
            // rather than the empty layout it was made from.
            var dropped = new MediaPanelPreference { Name = "Resume check" };
            panels.Add(dropped);
            string prefix = (string)typeof(MainWindow)
                .GetField("MediaPanelSessionPrefix", BindingFlags.Static | BindingFlags.NonPublic)!
                .GetValue(null)!;
            var plan = (Func<Task>)typeof(MainWindow).GetMethod("PlanFor", Hidden)!
                .Invoke(window, [prefix + dropped.Id])!;
            panels[^1] = dropped with { Layout = layout };
            string failure = "started";
            try { plan().GetAwaiter().GetResult(); }
            catch (InvalidOperationException error) { failure = error.Message; }
            panels.RemoveAt(panels.Count - 1);
            Check("a dropped panel comes back with what was saved since",
                failure == LocalizationManager.Text("請先選擇接收裝置。", "Select a receiver device first."),
                failure);
        }
        finally
        {
            window.Close(); Pump();
        }

        Console.WriteLine();
        Console.WriteLine(failures == 0
            ? $"All {checks} media-panel checks passed."
            : $"{failures} of {checks} media-panel checks FAILED.");
        return failures == 0 ? 0 : 1;
    }
}
