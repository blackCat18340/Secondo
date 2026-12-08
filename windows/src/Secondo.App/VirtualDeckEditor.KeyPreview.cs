namespace Secondo.App;

public partial class VirtualDeckEditor
{
    private const double KeyPreviewWidth = 232;
    private const double KeyPreviewHeight = 150;

    private const double KeyPreviewCell = 72;

    private bool _previewingKey;

    private double? _previewCell;

    private void ShowKeyPreview()
    {
        if (KeyPreviewHost == null) return;
        KeyPreviewHost.Children.Clear();
        if (_selected == null)
        {
            KeyPreviewHost.Width = KeyPreviewHost.Height = 0;
            return;
        }
        int columns = Math.Max(1, _selected.ColumnSpan);
        int rows = Math.Max(1, _selected.RowSpan);
        double cell = KeyPreviewCell;
        double gap = cell * VirtualDeckStyle.GapRatio;
        double width = columns * cell + (columns - 1) * gap;
        double height = rows * cell + (rows - 1) * gap;
        double scale = Math.Min(
            1,
            Math.Min(KeyPreviewWidth / width, KeyPreviewHeight / height));
        cell *= scale;
        width *= scale;
        height *= scale;

        _previewingKey = true;
        _previewCell = cell;
        Border view;
        try
        {
            view = CreateButtonView(_selected);
        }
        finally
        {
            _previewingKey = false;
            _previewCell = null;
        }
        view.Width = Math.Max(1, width);
        view.Height = Math.Max(1, height);
        view.IsHitTestVisible = false;
        ApplyKeyFace(view, cell, _selected);
        KeyPreviewHost.Children.Add(view);
        KeyPreviewHost.Width = width;
        KeyPreviewHost.Height = height;

        KeyColumnRuler.Width = width;
        KeyRowRuler.Height = height;
    }
}
