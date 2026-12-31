using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Client.Views.Overlay;

/// <summary>
/// Draws the lines of a <see cref="StrokeBoard"/>: over the monitor of who shares it, and over the picture of who
/// watches. Asks for no frames while the lines just stay, so that a game under it is not slowed down. UI thread.
/// </summary>
internal sealed class OverlayStrokesLayer : Control
{
    private const double WidthShare = 0.005;
    private const double MinLineWidth = 3;
    private const double LabelShare = 0.018;

    private readonly StrokeBoard _board;
    private bool _isFrameRequested;
    private IDisposable? _wake;

    /// <summary>The last line has faded away. The board may have got a new one meanwhile.</summary>
    public event Action? Emptied;

    public OverlayStrokesLayer(StrokeBoard board)
    {
        _board = board;
        IsHitTestVisible = false;
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Height <= 0)
            return;

        var width = Math.Max(MinLineWidth, Bounds.Height * WidthShare);

        foreach (var stroke in _board.Strokes)
        {
            if (stroke.ShownCount == 0)
                continue;

            using (context.PushOpacity(stroke.Opacity))
                Draw(context, stroke, width);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _board.Changed += OnChanged;
        OnChanged();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _board.Changed -= OnChanged;
        _wake?.Dispose();
        _wake = null;
        _isFrameRequested = false;
    }

    private void Draw(DrawingContext context, StrokeBoard.Stroke stroke, double width)
    {
        var brush = new SolidColorBrush(stroke.Color);
        var tip = At(stroke, stroke.ShownCount - 1);

        if (stroke.ShownCount == 1)
            context.DrawEllipse(brush, new Pen(Brushes.Black, width * 0.3), tip, width, width);
        else
        {
            var line = CreateLine(stroke);
            // The dark outline keeps the line readable over a bright picture
            context.DrawGeometry(null, CreatePen(new SolidColorBrush(Colors.Black, 0.6), width * 1.7), line);
            context.DrawGeometry(null, CreatePen(brush, width), line);
        }

        OverlayLabel.Draw(context, stroke.Author, tip, Bounds.Height * LabelShare, Bounds.Size);
    }

    private static Pen CreatePen(IBrush brush, double width) =>
        new(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    // Curves between the middles of the segments, with the points themselves pulling them: no corners at the points
    private StreamGeometry CreateLine(StrokeBoard.Stroke stroke)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(At(stroke, 0), isFilled: false);

        for (var i = 1; i < stroke.ShownCount - 1; i++)
        {
            var point = At(stroke, i);
            var next = At(stroke, i + 1);
            context.QuadraticBezierTo(point, new Point((point.X + next.X) / 2, (point.Y + next.Y) / 2));
        }

        context.LineTo(At(stroke, stroke.ShownCount - 1));
        context.EndFigure(isClosed: false);
        return geometry;
    }

    private Point At(StrokeBoard.Stroke stroke, int index)
    {
        var position = stroke.Points[index].Position;
        return new Point(position.X * Bounds.Width, position.Y * Bounds.Height);
    }

    private void OnChanged()
    {
        InvalidateVisual();
        RequestFrame();
    }

    private void RequestFrame()
    {
        if (_isFrameRequested || _board.Strokes.Count == 0 || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;

        _isFrameRequested = true;
        topLevel.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        if (!_isFrameRequested)
            return;

        _isFrameRequested = false;
        _wake?.Dispose();
        _wake = null;

        var next = _board.Advance();
        InvalidateVisual();

        if (next is { } wait && wait > TimeSpan.Zero)
            _wake = DispatcherTimer.RunOnce(RequestFrame, wait);
        else if (next != null)
            RequestFrame();
        else
            Dispatcher.UIThread.Post(() => Emptied?.Invoke());
    }
}
