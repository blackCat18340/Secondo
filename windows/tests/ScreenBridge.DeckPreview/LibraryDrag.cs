using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestLibraryDrag(string output)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var editor = new VirtualDeckEditor(new VirtualDeckLayout
        {
            Columns = 6, Rows = 3,
            Pages = [new VirtualDeckPage { Buttons = [] }],
        }, "Drag acceptance", 2400, 1080)
        { Left = -4000, Top = -4000, Width = 1380, Height = 840, ShowInTaskbar = false };
        editor.Show();
        Pump();
        var canvas = (Canvas)editor.FindName("DeckCanvas");
        var page = (VirtualDeckPage)typeof(VirtualDeckEditor).GetField("_page", flags)!.GetValue(editor)!;
        object grid = typeof(VirtualDeckEditor).GetMethod("GetDeckGridMetrics", flags)!.Invoke(editor, null)!;
        double left = (double)grid.GetType().GetProperty("Left")!.GetValue(grid)!;
        double top = (double)grid.GetType().GetProperty("Top")!.GetValue(grid)!;
        double cell = (double)grid.GetType().GetProperty("CellSize")!.GetValue(grid)!;
        double gap = (double)typeof(VirtualDeckEditor).GetField("_gap", flags)!.GetValue(editor)!;
        Point Cell(int column, int row) => new(left + column * (cell + gap) + cell / 2,
            top + row * (cell + gap) + cell / 2);
        var drop = typeof(VirtualDeckEditor).GetMethod("DeckCanvas_Drop", flags)!;
        var over = typeof(VirtualDeckEditor).GetMethod("DeckCanvas_DragOver", flags)!;
        DragEventArgs Event(string action, Point point, RoutedEvent routedEvent)
        {
            var args = (DragEventArgs)typeof(DragEventArgs).GetConstructors(flags).Single().Invoke(
                [new DataObject(typeof(string), action), DragDropKeyStates.LeftMouseButton,
                 DragDropEffects.Copy, canvas, point]);
            args.RoutedEvent = routedEvent;
            return args;
        }
        DragDropEffects Hover(string action, Point point)
        {
            DragEventArgs args = Event(action, point, DragDrop.DragOverEvent);
            over.Invoke(editor, [canvas, args]);
            return args.Effects;
        }
        try
        {
            for (int index = 0; index < 4; index++)
            {
                Point target = Cell(2 + index, 0);
                if (Hover("hotkey", target) != DragDropEffects.Copy)
                    throw new InvalidOperationException("An empty target rejects a library key.");
                DragEventArgs args = Event("hotkey", target, DragDrop.DropEvent);
                canvas.RaiseEvent(args);
                if (args.Effects != DragDropEffects.Copy || !args.Handled)
                    throw new InvalidOperationException("A successful drop was not consumed.");
                drop.Invoke(editor, [canvas, args]);
                if (page.Buttons.Count != index + 1 || page.Buttons[^1].Column != 2 + index
                    || page.Buttons[^1].Row != 0)
                    throw new InvalidOperationException("A drop created duplicate keys or changed the target.");
                if (Hover("hotkey", target) != DragDropEffects.None)
                    throw new InvalidOperationException("An occupied target is shown as available.");
            }
            DragEventArgs outside = Event("hotkey", new Point(left - 1, top + cell / 2), DragDrop.DropEvent);
            canvas.RaiseEvent(outside);
            if (outside.Effects != DragDropEffects.None || page.Buttons.Count != 4)
                throw new InvalidOperationException("Canvas padding was clamped onto a deck key.");
            if (Hover("appvolume.set", Cell(3, 2)) != DragDropEffects.Copy
                || Hover("appvolume.set", Cell(3, 0)) != DragDropEffects.None)
                throw new InvalidOperationException("The fader hover check ignores its full 1 x 2 footprint.");
            DragEventArgs fader = Event("appvolume.set", Cell(3, 2), DragDrop.DropEvent);
            canvas.RaiseEvent(fader);
            if (page.Buttons[^1].Column != 3 || page.Buttons[^1].Row != 1 || page.Buttons[^1].RowSpan != 2)
                throw new InvalidOperationException("Fader edge placement disagrees with hover.");

            var source = new Button { Tag = "hotkey" };
            typeof(VirtualDeckEditor).GetField("_suppressLibraryClickSource", flags)!.SetValue(editor, source);
            typeof(VirtualDeckEditor).GetMethod("AddButton_Click", flags)!.Invoke(editor,
                [source, new RoutedEventArgs(Button.ClickEvent)]);
            if (page.Buttons.Count != 5)
                throw new InvalidOperationException("A click following a drag creates another key.");
            var mouseDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
            typeof(VirtualDeckEditor).GetMethod("ActionLibraryButton_MouseDown", flags)!.Invoke(editor,
                [source, mouseDown]);
            typeof(VirtualDeckEditor).GetMethod("AddButton_Click", flags)!.Invoke(editor,
                [source, new RoutedEventArgs(Button.ClickEvent)]);
            if (page.Buttons.Count != 6)
                throw new InvalidOperationException("A fresh click is incorrectly suppressed after dragging.");
            Console.WriteLine("PASS  empty drops, consumed duplicate events, occupied hover, canvas padding and 1 x 2 edge placement");
            Console.WriteLine("PASS  drag-following click suppressed; fresh click still adds one key");
            Pump();
            RenderWindow(output, editor);
        }
        finally { editor.Close(); }
    }
}
