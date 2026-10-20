using System;
using System.Windows;
using System.Windows.Controls;

namespace ScreenBridge.App;

public partial class VirtualDeckEditor
{
    /// <summary>
    /// The biggest the preview key may grow to inside the popover, before
    /// the cell has to shrink to make a wide key fit.
    /// </summary>
    private const double KeyPreviewWidth = 232;
    private const double KeyPreviewHeight = 150;

    /// <summary>One cell of the preview, when there is room for it.</summary>
    private const double KeyPreviewCell = 72;

    /// <summary>Set while the popover's copy of the key is being built.</summary>
    private bool _previewingKey;

    /// <summary>
    /// The popover's cell, while it is drawing. Anything inside the key
    /// that scales with the cell has to scale with this one instead, or the
    /// preview stops being a preview.
    /// </summary>
    private double? _previewCell;

    /// <summary>
    /// Draws the selected key inside the appearance popover, using the same
    /// view the canvas uses, at the same proportions.
    /// </summary>
    /// <remarks>
    /// The spans, the colour, the icon and the title all change what this
    /// key looks like, and all of them are changed from somewhere other
    /// than the key. Redrawing it here is what turns two numbers into a
    /// shape you can judge.
    /// </remarks>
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
        gap *= scale;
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
        double inset = cell * (1 - _layout.KeyScale) / 2;
        view.Width = Math.Max(1, width - inset * 2);
        view.Height = Math.Max(1, height - inset * 2);
        view.IsHitTestVisible = false;
        ApplyKeyFace(view, cell, _selected);
        KeyPreviewHost.Children.Add(view);
        KeyPreviewHost.Width = width;
        KeyPreviewHost.Height = height;

        // The rulers measure this key, so they are exactly as long as it is.
        KeyColumnRuler.Width = width;
        KeyRowRuler.Height = height;
    }
}
