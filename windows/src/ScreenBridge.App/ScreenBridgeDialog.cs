using System.Windows.Automation;
using System.Windows.Shell;

namespace ScreenBridge.App;

internal sealed class ScreenBridgeDialog : Window
{
    private readonly MessageBoxButton _buttons;
    private MessageBoxResult _result = MessageBoxResult.None;

    private ScreenBridgeDialog(
        string message,
        string caption,
        MessageBoxButton buttons,
        MessageBoxImage image,
        MessageBoxResult defaultResult = MessageBoxResult.None,
        string? affirmativeLabel = null,
        string? negativeLabel = null)
    {
        _buttons = buttons;
        Title = caption;
        Width = 440;
        MaxHeight = 620;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Background = (Brush)FindResource("EditorCanvasBrush");
        Foreground = (Brush)FindResource("EditorInkBrush");
        FontFamily = (FontFamily)FindResource("EditorFontFamily");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 20,
            CornerRadius = new CornerRadius(12),
            ResizeBorderThickness = new Thickness(0),
            GlassFrameThickness = new Thickness(-1),
            UseAeroCaptionButtons = false,
        });

        var root = new Border
        {
            Style = (Style)FindResource("DialogSurface"),
            Padding = new Thickness(24, 20, 24, 24),
        };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition
        {
            Height = GridLength.Auto,
        });
        layout.RowDefinitions.Add(new RowDefinition
        {
            Height = GridLength.Auto,
        });
        layout.RowDefinitions.Add(new RowDefinition
        {
            Height = GridLength.Auto,
        });

        var header = new Grid();
        header.Children.Add(new TextBlock
        {
            Text = caption,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)FindResource("DialogTitle"),
        });
        layout.Children.Add(header);

        (string glyph, Brush foreground, Brush background) =
            VisualFor(image);
        var body = new Grid
        {
            Margin = new Thickness(0, 16, 0, 0),
        };
        body.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = GridLength.Auto,
        });
        body.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star),
        });
        var icon = new Border
        {
            Width = 20,
            Height = 24,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = image is MessageBoxImage.Warning or MessageBoxImage.Error
                ? Visibility.Visible : Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = glyph,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 16,
                Foreground = foreground,
            },
        };
        body.Children.Add(icon);
        var messageText = new TextBox
        {
            Text = message,
            MaxHeight = 390,
            Padding = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = (Brush)FindResource("EditorInkBrush"),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
        };
        AutomationProperties.SetName(messageText, message);
        Grid.SetColumn(messageText, 1);
        body.Children.Add(messageText);
        Grid.SetRow(body, 1);
        layout.Children.Add(body);

        var actions = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Orientation = Orientation.Horizontal,
        };
        foreach ((string label, MessageBoxResult result, bool recommended)
                 in Actions(buttons))
        {
            bool primary = defaultResult == MessageBoxResult.None
                ? recommended
                : result == defaultResult;
            var action = new Button
            {
                Margin = new Thickness(actions.Children.Count == 0 ? 0 : 8, 0, 0, 0),
                Content = result is MessageBoxResult.Yes or MessageBoxResult.OK
                    ? affirmativeLabel ?? label : negativeLabel ?? label,
                Style = (Style)FindResource(
                    primary ? "DialogPrimaryButton" : "DialogButton"),
                IsDefault = primary,
                IsCancel = result is MessageBoxResult.Cancel or MessageBoxResult.No,
            };
            MessageBoxResult selected = result;
            action.Click += (_, _) => CloseWith(selected);
            actions.Children.Add(action);
        }
        // No footer band: the buttons sit under the message they answer.
        var footer = new Border
        {
            Margin = new Thickness(0, 24, 0, 0),
            Child = actions,
        };
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
        root.Child = layout;
        Content = root;
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                CloseWith(DefaultCloseResult());
            }
        };
    }

    internal static MessageBoxResult Show(string messageBoxText) =>
        Show(null, messageBoxText, "ScreenBridge", MessageBoxButton.OK,
            MessageBoxImage.None);

    internal static MessageBoxResult Show(
        string messageBoxText,
        string caption) =>
        Show(null, messageBoxText, caption, MessageBoxButton.OK,
            MessageBoxImage.None);

    internal static MessageBoxResult Show(
        string messageBoxText,
        string caption,
        MessageBoxButton button) =>
        Show(null, messageBoxText, caption, button, MessageBoxImage.None);

    internal static MessageBoxResult Show(
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon) =>
        Show(null, messageBoxText, caption, button, icon);

    internal static MessageBoxResult Show(
        Window owner,
        string messageBoxText) =>
        Show(owner, messageBoxText, "ScreenBridge", MessageBoxButton.OK,
            MessageBoxImage.None);

    internal static MessageBoxResult Show(
        Window owner,
        string messageBoxText,
        string caption) =>
        Show(owner, messageBoxText, caption, MessageBoxButton.OK,
            MessageBoxImage.None);

    internal static MessageBoxResult Show(
        Window owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button) =>
        Show(owner, messageBoxText, caption, button, MessageBoxImage.None);

    internal static MessageBoxResult Show(
        Window? owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        string? affirmativeLabel = null,
        string? negativeLabel = null)
    {
        var dialog = new ScreenBridgeDialog(
            messageBoxText,
            caption,
            button,
            icon,
            affirmativeLabel: affirmativeLabel,
            negativeLabel: negativeLabel);
        if (owner != null && owner.IsLoaded)
        {
            dialog.Owner = owner;
            dialog.Topmost = owner.Topmost;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        _ = dialog.ShowDialog();
        return dialog._result == MessageBoxResult.None
            ? dialog.DefaultCloseResult()
            : dialog._result;
    }

    internal static MessageBoxResult Show(
        Window owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult)
    {
        var dialog = new ScreenBridgeDialog(
            messageBoxText,
            caption,
            button,
            icon,
            defaultResult);
        if (owner.IsLoaded)
        {
            dialog.Owner = owner;
            dialog.Topmost = owner.Topmost;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        _ = dialog.ShowDialog();
        return dialog._result == MessageBoxResult.None
            ? dialog.DefaultCloseResult()
            : dialog._result;
    }

    internal static Window CreatePreview(
        MessageBoxButton buttons,
        MessageBoxImage image,
        string? message = null,
        string? caption = null,
        MessageBoxResult defaultResult = MessageBoxResult.None,
        string? affirmativeLabel = null,
        string? negativeLabel = null) =>
        new ScreenBridgeDialog(
            message ?? LocalizationManager.Text(
                "這是一則 ScreenBridge 訊息。詳細內容保持可閱讀，也可以選取複製。",
                "This is a ScreenBridge message. Details remain readable and can be selected for copying."),
            caption ?? (image == MessageBoxImage.Error
                ? LocalizationManager.Text("發生錯誤", "Something went wrong")
                : LocalizationManager.Text("確認操作", "Confirm action")),
            buttons,
            image,
            defaultResult,
            affirmativeLabel,
            negativeLabel);

    // Operational failures must not disable a topmost Desktop Deck. Keep
    // errors visible in front of their owner without starting a modal loop.
    internal static void ShowNotice(Window owner, string message, string caption, MessageBoxImage image)
    {
        if (!owner.IsLoaded) return;
        var dialog = new ScreenBridgeDialog(message, caption, MessageBoxButton.OK, image)
        {
            Owner = owner,
            Topmost = owner.Topmost,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.Show();
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    private void CloseWith(MessageBoxResult result)
    {
        _result = result;
        Close();
    }

    private MessageBoxResult DefaultCloseResult() => _buttons switch
    {
        MessageBoxButton.OK => MessageBoxResult.OK,
        MessageBoxButton.OKCancel => MessageBoxResult.Cancel,
        MessageBoxButton.YesNo => MessageBoxResult.No,
        MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
        _ => MessageBoxResult.None,
    };

    private IEnumerable<(string Label, MessageBoxResult Result, bool Primary)>
        Actions(MessageBoxButton buttons)
    {
        string ok = LocalizationManager.Text("確定", "OK");
        string cancel = ResourceText("Common.Cancel", "Cancel");
        string yes = LocalizationManager.Text("是", "Yes");
        string no = LocalizationManager.Text("否", "No");
        return buttons switch
        {
            MessageBoxButton.OK => [(ok, MessageBoxResult.OK, true)],
            MessageBoxButton.OKCancel =>
            [
                (cancel, MessageBoxResult.Cancel, false),
                (ok, MessageBoxResult.OK, true),
            ],
            MessageBoxButton.YesNo =>
            [
                (no, MessageBoxResult.No, false),
                (yes, MessageBoxResult.Yes, true),
            ],
            MessageBoxButton.YesNoCancel =>
            [
                (cancel, MessageBoxResult.Cancel, false),
                (no, MessageBoxResult.No, false),
                (yes, MessageBoxResult.Yes, true),
            ],
            _ => [(ok, MessageBoxResult.OK, true)],
        };
    }

    private (string Glyph, Brush Foreground, Brush Background) VisualFor(
        MessageBoxImage image)
    {
        string resource = image switch
        {
            MessageBoxImage.Error => "DangerBrush",
            MessageBoxImage.Warning => "WarningBrush",
            MessageBoxImage.Question => "AccentBrush",
            _ => "AccentBrush",
        };
        Brush foreground = (Brush)FindResource(resource);
        Color color = foreground is SolidColorBrush solid
            ? solid.Color
            : Color.FromRgb(86, 200, 218);
        var background = new SolidColorBrush(Color.FromArgb(
            30,
            color.R,
            color.G,
            color.B));
        string glyph = image switch
        {
            MessageBoxImage.Error => "\uEA39",
            MessageBoxImage.Warning => "\uE7BA",
            MessageBoxImage.Question => "\uE897",
            _ => "\uE946",
        };
        return (glyph, foreground, background);
    }

    private string ResourceText(string key, string fallback) =>
        TryFindResource(key) as string ?? fallback;
}
