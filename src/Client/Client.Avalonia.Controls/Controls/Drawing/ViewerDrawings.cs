using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Drawing;

/// <summary>
/// The marks and the lines people draw over a picture or a monitor, until they fade away. UI thread.
/// </summary>
public sealed class ViewerDrawings : Panel
{
    private readonly MarksLayer _marks = new();
    private readonly StrokeBoard _strokes = new();

    public ViewerDrawings()
    {
        IsHitTestVisible = false;
        var strokes = new StrokesLayer(_strokes);
        Children.Add(strokes);
        Children.Add(_marks);
        _marks.Emptied += OnEmptied;
        strokes.Emptied += OnEmptied;
    }

    /// <summary>How many lines are shown, without the marks.</summary>
    public int StrokesCount => _strokes.Strokes.Count;

    public bool IsEmpty => _marks.IsEmpty && _strokes.Strokes.Count == 0;

    /// <summary>There is nothing left to show.</summary>
    public event Action? Emptied;

    /// <param name="point">Where on the monitor, from 0 to 1 in both directions.</param>
    public void ShowMark(Point point, Color color, string? label, int? authorId = null) =>
        _marks.Add(point, color, label, authorId);

    /// <summary>Shows a part of a line, or a mark.</summary>
    /// <param name="isOwn">Drawn right here, so shown at once.</param>
    public void Show(StrokePart part, bool isOwn = false)
    {
        if (part is { IsMark: true, Points: [var point] } && !_strokes.Knows(part))
            ShowMark(new Point(Math.Clamp(point.Position.X, 0, 1), Math.Clamp(point.Position.Y, 0, 1)), part.Color,
                part.Author, part.AuthorId);
        else
            _strokes.Add(part, isOwn);
    }

    /// <summary>Takes away everything of one viewer.</summary>
    public void RemoveAuthor(int authorId)
    {
        _strokes.RemoveAuthor(authorId);
        _marks.RemoveAuthor(authorId);
        OnEmptied();
    }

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
