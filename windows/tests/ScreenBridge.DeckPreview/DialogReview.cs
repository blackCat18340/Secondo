using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void CaptureDialogGeometry(string output, Window window)
    {
        var nodes = new List<object>();
        void Visit(DependencyObject current)
        {
            if (current is FrameworkElement element && element.IsVisible
                && element.ActualWidth > 0 && element.ActualHeight > 0)
            {
                string? label = element switch
                {
                    Button button => button.Content as string
                        ?? AutomationProperties.GetName(button),
                    TextBlock text => text.Text,
                    TextBox text when text.IsReadOnly => text.Text,
                    _ => null,
                };
                if (!string.IsNullOrWhiteSpace(label))
                {
                    Point point = element.TranslatePoint(new Point(), window);
                    var frame = new Rect(point, element.RenderSize);
                    // Record the visible part of scrollable native content.
                    for (DependencyObject? ancestor = element; ancestor != null;
                         ancestor = VisualTreeHelper.GetParent(ancestor))
                        if (ancestor is FrameworkElement clip && clip.ClipToBounds)
                            frame.Intersect(new Rect(clip.TranslatePoint(new Point(), window), clip.RenderSize));
                    frame.Intersect(new Rect(0, 0, window.ActualWidth, window.ActualHeight));
                    if (!frame.IsEmpty && frame.Width > 0 && frame.Height > 0)
                        nodes.Add(new
                        {
                            type = element is Button ? "Button" : "StaticText",
                            label,
                            frame = new { x = frame.X, y = frame.Y, width = frame.Width, height = frame.Height },
                        });
                    if (element is Button or TextBox) return;
                }
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++)
                Visit(VisualTreeHelper.GetChild(current, i));
        }
        Visit(window);
        File.WriteAllText(Path.ChangeExtension(output, ".json"), JsonSerializer.Serialize(new[]
        {
            new
            {
                type = "Application",
                source = "WPF production visual tree",
                frame = new { x = 0, y = 0, width = window.ActualWidth, height = window.ActualHeight },
                children = nodes,
            },
        }));
    }

    private static void CheckMessageDialogActions()
    {
        foreach ((MessageBoxButton buttons, MessageBoxResult escape) in new[]
        {
            (MessageBoxButton.OK, MessageBoxResult.OK),
            (MessageBoxButton.OKCancel, MessageBoxResult.Cancel),
            (MessageBoxButton.YesNo, MessageBoxResult.No),
            (MessageBoxButton.YesNoCancel, MessageBoxResult.Cancel),
        })
        {
            Window window = ScreenBridgeDialog.CreatePreview(buttons, MessageBoxImage.Information);
            window.ShowInTaskbar = false;
            window.Left = -4000;
            window.Top = -4000;
            window.Show();
            Pump();
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            object result = typeof(ScreenBridgeDialog).GetField("_result", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            if (!Equals(result, escape) || window.IsVisible)
                throw new InvalidOperationException($"Escape returned {result} for {buttons}; expected {escape}.");
        }
        Window confirm = ScreenBridgeDialog.CreatePreview(MessageBoxButton.YesNo,
            MessageBoxImage.Warning, defaultResult: MessageBoxResult.No);
        confirm.ShowInTaskbar = false;
        confirm.Left = -4000;
        confirm.Show();
        Pump();
        Button[] actions = DialogButtons(confirm).ToArray();
        if (actions.Length != 2 || actions.Count(b => b.IsDefault) != 1
            || actions.Any(b => b.ToolTip != null))
            throw new InvalidOperationException("The confirmation must only expose its two footer actions.");
        Button safe = actions.Single(b => b.IsDefault);
        if (safe.Content?.ToString() != LocalizationManager.Text("否", "No"))
            throw new InvalidOperationException("The explicit safe default changed.");
        actions.Single(b => !b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        object selected = typeof(ScreenBridgeDialog).GetField("_result", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(confirm)!;
        if (!Equals(selected, MessageBoxResult.Yes)) throw new InvalidOperationException("The Yes action did not return Yes.");
        Console.WriteLine("PASS: footer actions, explicit safe default and Escape results for all message button sets.");
    }

    private static IEnumerable<Button> DialogButtons(DependencyObject root)
    {
        if (root is Button button) { yield return button; yield break; }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (Button child in DialogButtons(VisualTreeHelper.GetChild(root, i)))
                yield return child;
    }

    private static void RenderDialogEditorCards(string output)
    {
        Directory.CreateDirectory(output);
        var storage = new VirtualDeckStorage(Path.Combine(output, "preview-store"));
        var editor = new VirtualDeckEditor(Layout(), "Desktop", 1920, 1080, storage)
        { Width = 1120, Height = 840, Left = -4000, Top = -4000, ShowInTaskbar = false };
        try
        {
            editor.Show(); Pump();
            ((Button)editor.FindName("DeckSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            RenderWindow(Path.Combine(output, "deck-settings.png"), editor, close: false);
            ((Button)editor.FindName("CloseDeckSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var key = ((Canvas)editor.FindName("DeckCanvas")).Children.OfType<Border>()
                .First(b => b.Tag is VirtualDeckButton).Tag;
            typeof(VirtualDeckEditor).GetField("_selected", flags)!.SetValue(editor, key);
            typeof(VirtualDeckEditor).GetMethod("UpdateInspector", flags)!.Invoke(editor, null);
            ((Button)editor.FindName("KeyActionsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            RenderWindow(Path.Combine(output, "key-actions.png"), editor, close: false);
            var sound = new VirtualDeckAsset { Id = "review-sound", Mime = "audio/wav", DisplayName = "Pipe", Path = @"C:\Sounds\pipe.wav" };
            typeof(VirtualDeckEditor).GetMethod("SelectSound", flags)!.Invoke(editor, [sound]);
            RenderWindow(Path.Combine(output, "sound-entry.png"), editor, close: false);
            // The sheet closes from the × in its header, named for screen readers.
            Button close = DialogButtons((Grid)editor.FindName("SoundEntryOverlay"))
                .Single(b => AutomationProperties.GetName(b) == (string)editor.FindResource("Common.Close"));
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            if (((Grid)editor.FindName("SoundEntryOverlay")).IsVisible)
                throw new InvalidOperationException("The sound entry footer did not close the sheet.");
        }
        finally { editor.Close(); }
        var media = new MediaLayoutEditor(new MediaLibraryStore(), new MediaLayout(), 1080, 2400, storage)
        { Left = -4000, Top = -4000, ShowInTaskbar = false };
        try
        {
            media.Show(); Pump();
            ((Button)media.FindName("PanelSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            RenderWindow(Path.Combine(output, "media-settings.png"), media, close: false);
            ((Button)media.FindName("ClosePanelSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            if (((Grid)media.FindName("PanelSettingsOverlay")).IsVisible)
                throw new InvalidOperationException("The media settings footer did not close the sheet.");
        }
        finally { media.Close(); }
        Console.WriteLine("PASS: production editor modal cards render and footer Close actions dismiss their sheets.");
    }
}
