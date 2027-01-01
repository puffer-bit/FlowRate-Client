using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Client.Avalonia.Localization;
using Client.Views.Overlay;
using Client.Views.Sessions.Hybrid;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>
/// Lies exactly over the frames in the view of a stream, without the black bars around them: takes the drawing of the
/// viewer and shows everybody's lines. A click without a movement is a mark.
/// </summary>
internal sealed class PictureDrawingLayer : Panel
{
    private const double ClickDistance = 4;
    // Closer points add nothing to see
    private const double MinDistance = 1.5;

    private static readonly Cursor DrawCursor = new(StandardCursorType.Cross);
    private static readonly Cursor ForbiddenCursor = new(StandardCursorType.No);

    private readonly StreamPictureView _picture;
    private readonly SampleDrawing _drawing;
    private readonly OverlayMarksLayer _marks = new();
    private Point? _pressedAt;
    private Point _last;
    private bool _isStroke;

    private PictureDrawingLayer(StreamPictureView picture, SampleDrawing drawing)
    {
        _picture = picture;
        _drawing = drawing;
        Children.Add(new OverlayStrokesLayer(drawing.Picture));
        Children.Add(_marks);
        // Without a background it would not be hit
        Background = Brushes.Transparent;
        // A double click would expand the picture
        DoubleTapped += (_, e) => e.Handled = true;
    }

    /// <summary>Puts the layer over the frames, under the statistics.</summary>
    public static void AddTo(StreamPictureView picture, SampleDrawing drawing)
    {
        if (picture.Content is not Panel content)
            return;

        foreach (var child in content.Children)
            if (child is PictureDrawingLayer)
                return;

        content.Children.Insert(1, new PictureDrawingLayer(picture, drawing));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _picture.AspectChanged += OnAspectChanged;
        _drawing.AllowedChanged += UpdateAllowed;
        UpdateAllowed();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _picture.AspectChanged -= OnAspectChanged;
        _drawing.AllowedChanged -= UpdateAllowed;
        Finish();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        base.MeasureOverride(availableSize);
        return default;
    }

    protected override void ArrangeCore(Rect finalRect)
    {
        if (_picture.Aspect is { } aspect && finalRect is { Width: > 0, Height: > 0 })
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
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || IsForbidden)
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
        {
            _marks.Add(ToShare(start), _drawing.Me.Color, _drawing.Me.Name, _drawing.Me.Id);
            _drawing.SendMark(ToShare(start));
        }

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
            _drawing.Sender.Begin();
            Add(start);
        }
        else if (Point.Distance(_last, point) < MinDistance)
            return;

        Add(point);
    }

    private void Add(Point point)
    {
        _last = point;
        _drawing.Picture.Add(_drawing.Sender.Add(ToShare(point)), isOwn: true);
    }

    private void Finish()
    {
        if (_isStroke)
            _drawing.Sender.End();

        _isStroke = false;
        _pressedAt = null;
    }

    private bool IsForbidden => _drawing.IsForbidden(_drawing.Me.Id);

    private Point ToShare(Point point) =>
        new(Math.Clamp(point.X / Bounds.Width, 0, 1), Math.Clamp(point.Y / Bounds.Height, 0, 1));

    private void OnAspectChanged(double aspect) => InvalidateArrange();

    private void UpdateAllowed()
    {
        IsHitTestVisible = _drawing.IsAllowed;
        Cursor = IsForbidden ? ForbiddenCursor : DrawCursor;
        // The others draw on, so it has to be said why we cannot
        ToolTip.SetTip(this, IsForbidden ? Strings.Get("hybrid.screen.drawing.forbidden") : null);

        if (IsForbidden || !_drawing.IsAllowed)
        {
            // Only our own marks are here
            _marks.RemoveAuthor(_drawing.Me.Id);
            Finish();
        }
    }
}
