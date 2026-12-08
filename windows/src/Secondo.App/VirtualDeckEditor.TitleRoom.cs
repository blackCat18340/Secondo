namespace Secondo.App;

public partial class VirtualDeckEditor
{
    private static readonly Typeface TitleFace = new(
        new FontFamily("Segoe UI Variable Text, Segoe UI, /Secondo.App;component/Assets/Fonts/#Noto Sans TC"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static readonly Brush RoomInk = Frozen(Color.FromRgb(0x85, 0x85, 0x8B));
    private static readonly Brush OverInk = Frozen(Color.FromRgb(0xFF, 0x8F, 0x93));

    private static (double Room, double Size) TitleRoom(VirtualDeckButton key)
    {
        const double cell = 100;
        double scale = Math.Min(1.35, 1 + (Math.Min(key.ColumnSpan, key.RowSpan) - 1) * .22);
        double lcd = cell * (key.ColumnSpan + (key.ColumnSpan - 1) * VirtualDeckStyle.GapRatio)
            - 2 * VirtualDeckStyle.LcdInset(cell);
        return ((lcd - cell * .08) * .94, cell * scale * .12);
    }

    private bool TitleOverflows(VirtualDeckButton key)
    {
        var (room, size) = TitleRoom(key);
        return TitleWidth(key.Title, size) > room;
    }

    private double TitleWidth(string text, double size) => new FormattedText(
        text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, TitleFace, size,
        Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;

    private void ButtonTitle_Fit(object sender, TextChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_selected != null && ButtonTitleTextBox.IsKeyboardFocusWithin)
        {
            var (room, size) = TitleRoom(_selected);
            string text = ButtonTitleTextBox.Text;
            if (TitleWidth(text, size) > room)
            {
                string fitted = text;
                while (fitted.Length > 0 && TitleWidth(fitted, size) > room) fitted = fitted[..^1];
                int caret = Math.Min(ButtonTitleTextBox.CaretIndex, fitted.Length);
                ButtonTitleTextBox.Text = fitted;
                ButtonTitleTextBox.CaretIndex = caret;
                return;
            }
        }
        ShowTitleRoom();
    }

    private void ShowTitleRoom()
    {
        if (ButtonTitleCount == null) return;
        if (_selected == null)
        {
            ButtonTitleCount.Text = string.Empty;
            return;
        }
        var (room, size) = TitleRoom(_selected);
        double wide = TitleWidth("國", size);
        double width = TitleWidth(ButtonTitleTextBox.Text, size);
        int most = (int)Math.Floor(room / wide);
        int used = (int)Math.Ceiling(width / wide - .05);
        ButtonTitleCount.Text = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", used, most);
        ButtonTitleCount.Foreground = width > room ? OverInk : RoomInk;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
