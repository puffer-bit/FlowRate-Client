using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Client.Views.Overlay;

/// <summary>
/// The marks and the lines of the viewers. They lie under everything else of the overlay, so they move into the clickable
/// one while it is open: its window is always below the windows that let clicks through. UI thread.
/// </summary>
internal sealed class ViewerDrawings : Panel
{
    private readonly OverlayMarksLayer _marks = new();
    private readonly StrokeBoard _strokes = new();

    public ViewerDrawings()
    {
        IsHitTestVisible = false;
        var strokes = new OverlayStrokesLayer(_strokes);
        Children.Add(strokes);
        Children.Add(_marks);
        _marks.Emptied += OnEmptied;
        strokes.Emptied += OnEmptied;
    }

    public bool IsEmpty => _marks.IsEmpty && _strokes.Strokes.Count == 0;

    /// <summary>There is nothing left to show.</summary>
    public event Action? Emptied;

    /// <param name="point">Where on the monitor, from 0 to 1 in both directions.</param>
    public void ShowMark(Point point, Color color, string? label) => _marks.Add(point, color, label);

    public void ShowStroke(StrokePart part) => _strokes.Add(part);

    public void Clear()
    {
        _strokes.Clear();
        _marks.Clear();
        OnEmptied();
    }

    private void OnEmptied()
    {
        if (IsEmpty)
            Emptied?.Invoke();
    }
}
