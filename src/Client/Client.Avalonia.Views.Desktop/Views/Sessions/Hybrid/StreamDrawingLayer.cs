using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Client.Avalonia.Controls.Drawing;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// Lies exactly over the frames of a stream, without the black bars around them: shows everybody's lines, and while the
/// pencil is on takes the mouse to draw ours. A click without a movement is a mark.
/// </summary>
public sealed class StreamDrawingLayer : Panel
{
    private const double ClickDistance = 4;
    // Closer points add nothing to see
    private const double MinDistance = 1.5;

    private static readonly Cursor DrawCursor = new(StandardCursorType.Cross);

    private readonly ViewerDrawings _drawings = new();
    private TopLevel? _topLevel;
    private Point? _pressedAt;
    private Point _last;
    private bool _isStroke;

    public StreamDrawingLayer()
    {
        Children.Add(_drawings);
        // Without a background it would not be hit
        Background = Brushes.Transparent;
        IsHitTestVisible = false;
        // With the pencil a double click is two marks. It neither expands the picture nor makes its window fullscreen
        DoubleTapped += (_, e) => e.Handled = true;
    }

    /// <summary>What is drawn on the stream; null where nobody draws, as over a camera.</summary>
    public StreamDrawingVM? Drawing
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
                return;

            if (field is { } previous)
            {
                Finish();
                previous.Drawn -= _drawings.Show;
                previous.AuthorRemoved -= _drawings.RemoveAuthor;
                previous.Cleared -= _drawings.Clear;
                previous.PropertyChanged -= OnDrawingChanged;
            }

            field = value;
            _drawings.Clear();

            if (value != null)
            {
                value.Drawn += _drawings.Show;
                value.AuthorRemoved += _drawings.RemoveAuthor;
                value.Cleared += _drawings.Clear;
                value.PropertyChanged += OnDrawingChanged;
            }

            UpdatePencil();
        }
    }

    /// <summary>The width of the frames over their height, null before the first one.</summary>
    public double? Aspect
    {
        get;
        set
        {
            field = value;
            InvalidateArrange();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The layer is never focused, so the key is taken from the whole window. Before its handlers: in fullscreen the
        // first press puts the pencil away, and only the next one leaves it
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        _topLevel?.RemoveHandler(KeyDownEvent, OnKeyDown);
        _topLevel = null;
        Finish();
    }

    // Takes no room of its own, whatever is drawn
    protected override Size MeasureOverride(Size availableSize)
    {
        base.MeasureOverride(availableSize);
        return default;
    }

    protected override void ArrangeCore(Rect finalRect)
    {
        if (Aspect is { } aspect and > 0 && finalRect is { Width: > 0, Height: > 0 })
        {
            var width = Math.Min(finalRect.Width, finalRect.Height * aspect);
            finalRect = finalRect.CenterRect(new Rect(0, 0, width, width / aspect));
        }

        base.ArrangeCore(finalRect);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        // The right button still opens the menu of the stream
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Drawing is not { IsPencilOn: true })
            return;

        _pressedAt = _last = e.GetPosition(this);
        _isStroke = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_pressedAt is not { } start)
            return;

        foreach (var point in e.GetIntermediatePoints(this))
            MoveTo(start, point.Position);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_pressedAt is { } start && !_isStroke)
            Drawing?.Mark(ToShare(start));

        Finish();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Finish();
    }

    private void MoveTo(Point start, Point point)
    {
        if (!_isStroke)
        {
            if (Point.Distance(start, point) < ClickDistance)
                return;

            _isStroke = true;
            Drawing?.Begin();
            Add(start);
        }
        else if (Point.Distance(_last, point) < MinDistance)
            return;

        Add(point);
    }

    private void Add(Point point)
    {
        _last = point;
        Drawing?.Add(ToShare(point));
    }

    private void Finish()
    {
        if (_isStroke)
            Drawing?.End();

        _isStroke = false;
        _pressedAt = null;
    }

    private Point ToShare(Point point) =>
        new(Math.Clamp(point.X / Bounds.Width, 0, 1), Math.Clamp(point.Y / Bounds.Height, 0, 1));

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !IsEffectivelyVisible || Drawing is not { IsPencilOn: true } drawing)
            return;

        drawing.PutPencilAway();
        e.Handled = true;
    }

    private void OnDrawingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StreamDrawingVM.IsPencilOn))
            UpdatePencil();
    }

    private void UpdatePencil()
    {
        var isOn = Drawing is { IsPencilOn: true };
        IsHitTestVisible = isOn;
        Cursor = isOn ? DrawCursor : null;

        // Taken away in the middle of a line
        if (!isOn)
            Finish();
    }
}
