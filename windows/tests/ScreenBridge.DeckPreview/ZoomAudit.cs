using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    /// <summary>
    /// What the zoom and pan of the workbench actually do.
    /// </summary>
    /// <remarks>
    /// The deck scales through a LayoutTransform and pans through a
    /// RenderTransform, while the column and row rulers are a separate
    /// sibling sized to the deck's *unscaled* size. So every question about
    /// them is a question about whether two boxes still line up, which is
    /// measurable rather than arguable. This reports the measurements and
    /// leaves the judgement to the reader.
    /// </remarks>
    private static void AuditZoom(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var findings = new List<string>();

        var layout = new VirtualDeckLayout { Columns = 12, Rows = 12,
            Pages = [new VirtualDeckPage { Name = "Main" }] };
        var editor = new VirtualDeckEditor(layout, "Samsung SM-A715F", 2400, 1080)
        { Width = 1380, Height = 840, ShowInTaskbar = false, Left = -4000, Top = -4000 };
        editor.Show();
        Pump();

        var frame = (Border)editor.FindName("DevicePreviewFrame");
        var rulers = (Grid)editor.FindName("DeviceRulerHost");
        var viewport = (Grid)editor.FindName("CanvasViewport");
        var rows = (TextBox)editor.FindName("RowCountTextBox");
        var columns = (TextBox)editor.FindName("ColumnCountTextBox");
        var reset = (Button)editor.FindName("ZoomResetButton");
        var phone = (CheckBox)editor.FindName("PhoneFrameCheckBox");
        var settings = (Button)editor.FindName("DeckSettingsButton");
        var zoomField = typeof(VirtualDeckEditor).GetField("_zoom", flags)!;
        var panField = typeof(VirtualDeckEditor).GetField("_panTransform", flags)!;
        var fit = typeof(VirtualDeckEditor).GetMethod("ResetView", flags)!;
        var showZoom = typeof(VirtualDeckEditor).GetMethod("ShowZoom", flags)!;
        var ensure = typeof(VirtualDeckEditor).GetMethod("EnsureCanvasTransforms", flags)!;

        double Zoom() => (double)zoomField.GetValue(editor)!;
        TranslateTransform Pan()
        {
            ensure.Invoke(editor, null);
            return (TranslateTransform)panField.GetValue(editor)!;
        }
        void Say(string line) { findings.Add(line); Console.WriteLine(line); }
        // The rulers fade rather than vanish, so a reading taken straight
        // after the change catches the animation half way.
        void Settle()
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(320);
            while (DateTime.UtcNow < until) { Pump(); System.Threading.Thread.Sleep(10); }
        }
        string Num(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

        // Where a thing really is, in the viewport everything is clipped to.
        Rect Where(FrameworkElement element)
        {
            if (!element.IsVisible || element.ActualWidth <= 0) return Rect.Empty;
            return element.TransformToVisual(viewport).TransformBounds(
                new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }

        Say("== 12x12, phone frame on, as opened ==");
        Say($"zoom {Num(Zoom())}  viewport {Num(viewport.ActualWidth)}x{Num(viewport.ActualHeight)}");
        Rect deck = Where(frame), ruler = Where(rulers);
        Say($"deck drawn at {Num(deck.Width)}x{Num(deck.Height)} at ({Num(deck.X)},{Num(deck.Y)})");
        Say($"rulers box   {Num(ruler.Width)}x{Num(ruler.Height)} at ({Num(ruler.X)},{Num(ruler.Y)})");
        Say(Math.Abs(ruler.Width - deck.Width) < 2
            ? "  rulers match the drawn deck"
            : $"  BUG rulers are {Num(Math.Abs(ruler.Width - deck.Width))}px wider than the deck they label");

        Rect rowsBox = Where(rows), columnsBox = Where(columns);
        Say($"rows box at ({Num(rowsBox.X)},{Num(rowsBox.Y)})  cols box at ({Num(columnsBox.X)},{Num(columnsBox.Y)})");
        Say(rowsBox.IsEmpty || rowsBox.X < 0 || rowsBox.Right > viewport.ActualWidth
            ? "  BUG the rows field is outside the viewport, so it is clipped away"
            : "  the rows field is inside the viewport");
        Say(columnsBox.IsEmpty || columnsBox.Y < 0
            ? "  BUG the columns field is above the viewport, so it is clipped away"
            : "  the columns field is inside the viewport");

        var applyZoom = typeof(VirtualDeckEditor).GetMethod("ApplyZoom", flags)!;
        var panBy = typeof(VirtualDeckEditor).GetMethod("PanBy", flags)!;
        void ZoomTo(double factor) => applyZoom.Invoke(editor,
            [factor, new Point(frame.ActualWidth / 2, frame.ActualHeight / 2)]);

        Say("");
        Say("== zoom in to 2x, the way Ctrl+wheel does ==");
        ZoomTo(2);
        Pump();
        deck = Where(frame); ruler = Where(rulers);
        Say($"deck drawn at {Num(deck.Width)}x{Num(deck.Height)}, rulers box {Num(ruler.Width)}x{Num(ruler.Height)}");
        Say(Math.Abs(ruler.Width - deck.Width) < 2
            ? "  rulers followed the zoom"
            : "  BUG rulers did not follow the zoom: they still label the old size");
        Say($"reset affordance visible: {reset.Visibility}  reading '{reset.Content}'");
        Rect ruler2x = Where(rulers);
        Say($"rulers box {Num(ruler2x.Width)} vs deck {Num(deck.Width)}");

        Say("");
        Say("== pan while at 100% ==");
        var resetClick = typeof(VirtualDeckEditor).GetMethod("ResetZoom_Click", flags)!;
        resetClick.Invoke(editor, [editor, new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
        Pump();
        Say($"after reset: zoom {Num(Zoom())}  reset affordance {reset.Visibility}");
        panBy.Invoke(editor, [new Vector(4000, 0)]);
        Pump();
        deck = Where(frame);
        Say($"dragged the deck 4000px: it is now at ({Num(deck.X)},{Num(deck.Y)}), viewport is {Num(viewport.ActualWidth)} wide");
        bool offScreen = deck.IsEmpty || deck.X > viewport.ActualWidth || deck.Right < 0;
        Say(offScreen && reset.Visibility != Visibility.Visible
            ? "  BUG the deck is off screen and no reset affordance is shown, so there is no way back"
            : offScreen ? "  the deck is off screen but the reset affordance is shown"
            : "  the deck is still on screen");
        Say($"rulers moved with it? box x {Num(Where(rulers).X)} (was {Num(ruler.X)})");
        Settle();
        Say($"chrome after a drag: rulers opacity {Num(rulers.Opacity)}, deck settings opacity {Num(settings.Opacity)}");
        Say(rulers.Opacity < 0.1 && settings.Opacity < 0.1
            ? "  dragging put the counts and the deck settings away"
            : "  BUG the counts and the deck settings are still shown over a dragged deck");
        resetClick.Invoke(editor, [editor, new RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
        Pump();

        Say("");
        Say("== does changing the grid keep the view? ==");
        ZoomTo(2);
        panBy.Invoke(editor, [new Vector(120, 0)]);
        Pump();
        fit.Invoke(editor, null);
        Pump();
        Say($"after the grid is applied (which calls ResetView): zoom {Num(Zoom())}, pan x {Num(Pan().X)}");
        Say(Math.Abs(Zoom() - 2) > 0.01 || Math.Abs(Pan().X - 120) > 1
            ? "  BUG changing the grid throws away the zoom and the pan the user set"
            : "  the view survived");
        Settle();
        Say($"zoomed in: rulers opacity {Num(rulers.Opacity)} hit-test {rulers.IsHitTestVisible}, "
            + $"deck settings opacity {Num(settings.Opacity)} hit-test {settings.IsHitTestVisible}");
        Say(rulers.Opacity < 0.1 && !rulers.IsHitTestVisible
                && settings.Opacity < 0.1 && !settings.IsHitTestVisible
            ? "  both got out of the way"
            : "  BUG they are still drawn over a deck that runs off every edge");
        resetClick.Invoke(editor, [editor, new RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
        Pump();
        Settle();
        Say($"after reset: zoom {Num(Zoom())}, pan x {Num(Pan().X)}, "
            + $"rulers opacity {Num(rulers.Opacity)}, deck settings opacity {Num(settings.Opacity)}");
        Say(Math.Abs(Zoom() - 1) < 0.001 && rulers.Opacity > 0.9 && rulers.IsHitTestVisible
                && settings.Opacity > 0.9
            ? "  back to 100%, and both came back with it"
            : "  BUG the resting view did not come back, so the counts cannot be edited again");

        Say("");
        Say("== the strip along the bottom is not the workbench ==");
        var onFooter = typeof(VirtualDeckEditor).GetMethod("OnFooter", flags)!;
        var footer = (FrameworkElement)editor.FindName("CanvasFooterBar");
        bool footerClaimed = (bool)onFooter.Invoke(editor, [footer])!;
        bool exportClaimed = false;
        foreach (object child in ((System.Windows.Controls.Panel)footer).Children)
        {
            if (child is Button button) exportClaimed |= (bool)onFooter.Invoke(editor, [button])!;
        }
        bool deckClaimed = (bool)onFooter.Invoke(editor, [frame])!;
        Say($"footer itself {footerClaimed}, a button on it {exportClaimed}, the deck {deckClaimed}");
        Say(footerClaimed && exportClaimed && !deckClaimed
            ? "  wheel and drag skip the strip and still work on the deck"
            : "  BUG the strip and the workbench are not told apart");

        Say("");
        Say("== the component library coming and going ==");
        var libraryClick = typeof(VirtualDeckEditor).GetMethod("LibraryHandle_Click", flags)!;
        double openWidth = viewport.ActualWidth;
        Rect openDeck = Where(frame);
        libraryClick.Invoke(editor, [editor, new RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
        Settle(); Settle();
        Rect shutDeck = Where(frame);
        Say($"library open: viewport {Num(openWidth)}, deck centred at {Num(openDeck.X + openDeck.Width / 2)}");
        Say($"library shut: viewport {Num(viewport.ActualWidth)}, deck centred at {Num(shutDeck.X + shutDeck.Width / 2)}");
        Say($"zoom {Num(Zoom())}, rulers opacity {Num(rulers.Opacity)}, rulers {Num(Where(rulers).Width)} vs deck {Num(shutDeck.Width)}");
        Say(Math.Abs(Where(rulers).Width - shutDeck.Width) < 2
            ? "  the rulers still match the deck after the library moved"
            : "  BUG the library moving left the rulers labelling the wrong width");
        Say(Math.Abs(shutDeck.X + shutDeck.Width / 2 - viewport.ActualWidth / 2) < 60
            ? "  the deck is still about centred in what is left"
            : "  BUG the deck did not re-centre when the library went away");
        libraryClick.Invoke(editor, [editor, new RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
        Settle(); Settle();
        Say($"library back: deck {Num(Where(frame).Width)}, rulers {Num(Where(rulers).Width)}, zoom {Num(Zoom())}");

        Say("");
        Say("== what the phone frame switch actually changes ==");
        string Look() => string.Create(CultureInfo.InvariantCulture,
            $"background {(frame.Background as SolidColorBrush)?.Color.ToString() ?? "none"}, "
            + $"border {Num(frame.BorderThickness.Left)}, corner {Num(frame.CornerRadius.TopLeft)}, "
            + $"size {Num(frame.Width)}x{Num(frame.Height)}, margin {frame.Margin}");
        Say("framed:   " + Look());
        phone.IsChecked = false;
        Pump();
        Say("unframed: " + Look());
        rowsBox = Where(rows);
        Rect bare = Where(frame);
        var panel = ((Canvas)editor.FindName("DeckCanvas")).Children.OfType<Border>()
            .FirstOrDefault(child => child.Tag is not VirtualDeckButton);
        Say($"unframed deck frame from x {Num(bare.X)} to {Num(bare.Right)} in a {Num(viewport.ActualWidth)} viewport");
        if (panel != null)
        {
            Rect panelBox = Where(panel);
            Say($"the panel the keys sit on: {Num(panelBox.Width)}px, from x {Num(panelBox.X)} to {Num(panelBox.Right)}");
            Say($"  blank left {Num(Math.Max(0, panelBox.X))}, blank right "
                + $"{Num(Math.Max(0, viewport.ActualWidth - panelBox.Right))}, "
                + $"cut left {Num(Math.Max(0, -panelBox.X))}, "
                + $"cut right {Num(Math.Max(0, panelBox.Right - viewport.ActualWidth))}");
        }
        var rowOffset = (TranslateTransform)editor.FindName("RowRulerOffset");
        var columnOffset = (TranslateTransform)editor.FindName("ColumnRulerOffset");
        columnsBox = Where(columns);
        Say($"unframed rows box at ({Num(rowsBox.X)},{Num(rowsBox.Y)}) opacity {Num(rows.Opacity)}, "
            + $"held back by {Num(rowOffset.X)}");
        Say($"unframed cols box at ({Num(columnsBox.X)},{Num(columnsBox.Y)}), "
            + $"held back by {Num(columnOffset.Y)}");
        Say(rowsBox.IsEmpty || rowsBox.X < 0 || rowsBox.Right > viewport.ActualWidth
            ? "  BUG with the phone frame off, the rows field is clipped out of the viewport"
            : "  the rows field is still reachable with the phone frame off");

        Say("");
        Say("== framed, zoomed in, as the screenshot shows ==");
        phone.IsChecked = true;
        Pump();
        resetClick.Invoke(editor, [editor, new RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
        Pump();
        ZoomTo(1.46);
        Pump();
        deck = Where(frame);
        Say($"at {Num(Zoom())}: deck from x {Num(deck.X)} to {Num(deck.Right)}, viewport {Num(viewport.ActualWidth)}");
        Say($"  margin now {frame.Margin.Left}/{frame.Margin.Right} unscaled, "
            + $"{Num(frame.Margin.Left * Zoom())}/{Num(frame.Margin.Right * Zoom())} as drawn");
        Say($"  blank left {Num(Math.Max(0, deck.X))}, cut left {Num(Math.Max(0, -deck.X))}, "
            + $"cut right {Num(Math.Max(0, deck.Right - viewport.ActualWidth))}, "
            + $"blank right {Num(Math.Max(0, viewport.ActualWidth - deck.Right))}");
        Say(Math.Abs(Math.Max(0, -deck.X) - Math.Max(0, deck.Right - viewport.ActualWidth)) < 24
            ? "  the deck is evenly placed"
            : "  BUG the deck is pushed to one side, blank on one edge and cut on the other");
        panBy.Invoke(editor, [new Vector(4000, 0)]);
        Pump();
        deck = Where(frame);
        Say($"dragged hard right: deck from {Num(deck.X)} to {Num(deck.Right)}");
        Say(deck.X <= 1 && deck.Right >= viewport.ActualWidth - 1
            ? "  the drag stopped at the deck's own edge, with no blank beside it"
            : $"  BUG dragging opened a blank band of {Num(Math.Max(0, deck.X))}px "
                + $"while {Num(Math.Max(0, deck.Right - viewport.ActualWidth))}px stayed cut off");
        resetClick.Invoke(editor, [editor, new RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
        Pump();

        Say("");
        Say("== how big a grid stays workable ==");
        var editorLayout = (VirtualDeckLayout)typeof(VirtualDeckEditor)
            .GetField("_layout", flags)!.GetValue(editor)!;
        var render = typeof(VirtualDeckEditor).GetMethod("RenderDeck", flags)!;
        phone.IsChecked = false;
        Pump();
        foreach (int side in new[] { 12, 25, 50, 75, 100 })
        {
            editorLayout.Columns = editorLayout.Rows = side;
            typeof(VirtualDeckEditor).GetMethod("SyncGridSizeSelectors", flags)!.Invoke(editor, null);
            typeof(VirtualDeckEditor).GetMethod("UpdateDevicePreview", flags)!.Invoke(editor, null);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            render.Invoke(editor, null);
            Pump();
            clock.Stop();
            var canvas = (Canvas)editor.FindName("DeckCanvas");
            Say($"{side}x{side}: {side * side} cells, {canvas.Children.Count} visuals, "
                + $"deck {Num(frame.Width)}px, one RenderDeck {clock.ElapsedMilliseconds} ms");
        }

        Say("");
        Say("== 25x25 in use ==");
        editorLayout.Columns = editorLayout.Rows = 25;
        typeof(VirtualDeckEditor).GetMethod("SyncGridSizeSelectors", flags)!.Invoke(editor, null);
        typeof(VirtualDeckEditor).GetMethod("UpdateDevicePreview", flags)!.Invoke(editor, null);
        resetClick.Invoke(editor, [editor, new RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
        render.Invoke(editor, null);
        Pump();
        Settle();
        deck = Where(frame);
        rowsBox = Where(rows); columnsBox = Where(columns);
        Say($"deck {Num(frame.Width)}x{Num(frame.Height)} at zoom {Num(Zoom())}, "
            + $"viewport {Num(viewport.ActualWidth)}x{Num(viewport.ActualHeight)}");
        Say($"deck drawn from x {Num(deck.X)} to {Num(deck.Right)}  "
            + $"(blank on the left {Num(Math.Max(0, deck.X))}, "
            + $"cut off left {Num(Math.Max(0, -deck.X))}, "
            + $"cut off right {Num(Math.Max(0, deck.Right - viewport.ActualWidth))})");
        Say($"rows field at ({Num(rowsBox.X)},{Num(rowsBox.Y)}), cols field at ({Num(columnsBox.X)},{Num(columnsBox.Y)})");
        bool reachable = !rowsBox.IsEmpty && rowsBox.X >= 0 && rowsBox.Y >= 0
            && rowsBox.Right <= viewport.ActualWidth && rowsBox.Bottom <= viewport.ActualHeight
            && !columnsBox.IsEmpty && columnsBox.X >= 0 && columnsBox.Y >= 0
            && columnsBox.Bottom <= viewport.ActualHeight;
        Say(reachable ? "  both counts are reachable at 25x25"
            : "  BUG a count is off the workbench at 25x25");
        ZoomTo(0.4);
        Pump(); Settle();
        Say($"zoomed out to {Num(Zoom())}: deck drawn {Num(Where(frame).Width)}px wide, "
            + $"chrome opacity {Num(rulers.Opacity)}");
        resetClick.Invoke(editor, [editor, new RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent)]);
        Pump(); Settle();
        Say($"back at {Num(Zoom())}: chrome opacity {Num(rulers.Opacity)}");

        editor.Close();
        File.WriteAllLines(Path.Combine(output, "zoom-audit.txt"), findings);
        Console.WriteLine();
        Console.WriteLine("wrote " + Path.Combine(output, "zoom-audit.txt"));
    }
}
