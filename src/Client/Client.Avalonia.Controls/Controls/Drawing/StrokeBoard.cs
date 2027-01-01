using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;

namespace Client.Avalonia.Controls.Drawing;

/// <param name="Position">Where on the picture, from 0 to 1 in both directions.</param>
/// <param name="Time">When it was drawn, by the clock of its author.</param>
public readonly record struct StrokePoint(Point Position, TimeSpan Time);

/// <summary>The next points of a line. A line begins with its first part and has no last one: it just fades away.</summary>
/// <param name="IsMark">Its one point is a mark, unless the line it belongs to is known already.</param>
public sealed record StrokePart(int StrokeId, int AuthorId, string Author, Color Color, IReadOnlyList<StrokePoint> Points,
    bool IsMark = false);

/// <summary>
/// The lines people draw over a picture, until they fade away. Knows neither where they come from nor where they are
/// shown. UI thread.
/// </summary>
public sealed class StrokeBoard(TimeProvider? time = null)
{
    private const int MaxStrokesOfAuthor = 12;
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan Fade = TimeSpan.FromSeconds(0.8);

    // Longer than the time between two parts, so that a line grows evenly and not in jumps
    private static readonly TimeSpan PlayoutDelay = TimeSpan.FromMilliseconds(60);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly List<Stroke> _strokes = [];

    public IReadOnlyList<Stroke> Strokes => _strokes;

    /// <summary>There is something new to draw, or nothing any more.</summary>
    public event Action? Changed;

    /// <param name="isOwn">Drawn right here, so shown at once.</param>
    public void Add(StrokePart part, bool isOwn = false)
    {
        // They come from other people
        var points = part.Points.Where(point => double.IsFinite(point.Position.X) && double.IsFinite(point.Position.Y))
            .Select(point => point with
            {
                Position = new Point(Math.Clamp(point.Position.X, 0, 1), Math.Clamp(point.Position.Y, 0, 1))
            }).ToList();

        if (points.Count == 0)
            return;

        var stroke = Find(part);

        if (stroke == null)
        {
            if (_strokes.Count(known => known.AuthorId == part.AuthorId) >= MaxStrokesOfAuthor)
                _strokes.Remove(_strokes.First(known => known.AuthorId == part.AuthorId));

            stroke = new Stroke(part, points[0].Time, isOwn ? TimeSpan.Zero : PlayoutDelay, _time);
            _strokes.Add(stroke);
        }

        stroke.Add(points);
        Changed?.Invoke();
    }

    /// <summary>The line this part belongs to is here already.</summary>
    public bool Knows(StrokePart part) => Find(part) != null;

    /// <summary>Takes away everything one person has drawn.</summary>
    public void RemoveAuthor(int authorId)
    {
        if (_strokes.RemoveAll(stroke => stroke.AuthorId == authorId) > 0)
            Changed?.Invoke();
    }

    public void Clear()
    {
        if (_strokes.Count == 0)
            return;

        _strokes.Clear();
        Changed?.Invoke();
    }

    /// <summary>Shows the points whose time has come and forgets the lines that are gone.</summary>
    /// <returns>When the picture changes next by itself; null when it does not.</returns>
    public TimeSpan? Advance()
    {
        TimeSpan? next = null;

        for (var i = _strokes.Count - 1; i >= 0; i--)
        {
            var stroke = _strokes[i];
            var wait = stroke.Advance();

            if (stroke.Opacity <= 0)
                _strokes.RemoveAt(i);
            else if (next == null || wait < next)
                next = wait;
        }

        return next;
    }

    private Stroke? Find(StrokePart part) =>
        _strokes.Find(known => known.Id == part.StrokeId && known.AuthorId == part.AuthorId);

    public sealed class Stroke
    {
        // Minutes of drawing without a pause; the oldest part goes first
        private const int MaxPoints = 3000;

        private readonly List<StrokePoint> _points = [];
        private readonly TimeSpan _firstTime;
        private readonly TimeSpan _delay;
        private readonly TimeProvider _time;
        private readonly long _startedAt;
        private long _changedAt;

        public Stroke(StrokePart part, TimeSpan firstTime, TimeSpan delay, TimeProvider time)
        {
            Id = part.StrokeId;
            AuthorId = part.AuthorId;
            Author = part.Author;
            Color = part.Color;
            _firstTime = firstTime;
            _delay = delay;
            _time = time;
            _startedAt = time.GetTimestamp();
        }

        public int Id { get; }
        public int AuthorId { get; }
        public string Author { get; }
        public Color Color { get; }

        /// <summary>How many of <see cref="Points"/> are to be drawn already.</summary>
        public int ShownCount { get; private set; }

        public IReadOnlyList<StrokePoint> Points => _points;

        // Counted from the last point, so a line whose end was lost on the way goes too
        public double Opacity => Math.Clamp(1 - (_time.GetElapsedTime(_changedAt) - Hold) / Fade, 0, 1);

        public void Add(IReadOnlyList<StrokePoint> points)
        {
            _points.AddRange(points);
            _changedAt = _time.GetTimestamp();

            if (_points.Count <= MaxPoints)
                return;

            var extra = _points.Count - MaxPoints;
            _points.RemoveRange(0, extra);
            ShownCount = Math.Max(0, ShownCount - extra);
        }

        /// <returns>When this line changes next by itself.</returns>
        public TimeSpan Advance()
        {
            var time = _firstTime + _time.GetElapsedTime(_startedAt) - _delay;

            while (ShownCount < _points.Count && (_delay == TimeSpan.Zero || _points[ShownCount].Time <= time))
                ShownCount++;

            var untilFade = Hold - _time.GetElapsedTime(_changedAt);
            return ShownCount < _points.Count || untilFade < TimeSpan.Zero ? TimeSpan.Zero : untilFade;
        }
    }
}
