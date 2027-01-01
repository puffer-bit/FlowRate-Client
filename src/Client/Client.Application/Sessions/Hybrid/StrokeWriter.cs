using Client.Core.Sessions.Hybrid;
using Shared.Validation;

namespace Client.Application.Sessions.Hybrid;

/// <summary>
/// Turns what one person draws into parts to send: the points are gathered for a while, not sent one by one.
/// </summary>
/// <param name="send">Called on any thread, one part at a time.</param>
public sealed class StrokeWriter(Action<ScreenStrokePart> send, TimeProvider? time = null) : IDisposable
{
    // The server passes on 25 parts a second and drops the rest
    private static readonly TimeSpan SendInterval = TimeSpan.FromMilliseconds(50);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private readonly List<DrawnPoint> _pending = [];
    private ITimer? _timer;
    private DrawnPoint? _lastSent;
    private long _begunAt;
    private int _strokeId;

    /// <summary>Begins another line. The one before it, if not ended yet, ends here.</summary>
    /// <returns>The number of the line.</returns>
    public int Begin()
    {
        lock (_lock)
        {
            Finish();
            _begunAt = _time.GetTimestamp();
            _lastSent = null;
            _timer = _time.CreateTimer(_ => OnTimer(), null, SendInterval, SendInterval);
            return ++_strokeId;
        }
    }

    /// <returns>The same point for the picture of its author, who waits for nothing.</returns>
    public DrawnPoint Add(double x, double y)
    {
        lock (_lock)
        {
            var point = new DrawnPoint(x, y, _time.GetElapsedTime(_begunAt));
            if (_timer != null)
                _pending.Add(point);
            return point;
        }
    }

    public void End()
    {
        lock (_lock)
            Finish();
    }

    /// <summary>Puts a mark: a line of one point.</summary>
    public ScreenStrokePart Mark(double x, double y)
    {
        lock (_lock)
        {
            Finish();
            var mark = new ScreenStrokePart(++_strokeId, [new DrawnPoint(x, y, TimeSpan.Zero)]);
            send(mark);
            return mark;
        }
    }

    public void Dispose() => End();

    private void OnTimer()
    {
        lock (_lock)
            Flush();
    }

    private void Finish()
    {
        _timer?.Dispose();
        _timer = null;
        Flush();
    }

    private void Flush()
    {
        if (_pending.Count == 0)
            return;

        // Alone it would look like a mark to whoever missed the beginning of the line
        if (_pending.Count == 1 && _lastSent is { } last)
            _pending.Insert(0, last);

        _lastSent = _pending[^1];
        send(new ScreenStrokePart(_strokeId, Thin(_pending)));
        _pending.Clear();
    }

    // A fast mouse gives more points than fit. Another message would be over the limit, and nobody sees the difference
    private static DrawnPoint[] Thin(List<DrawnPoint> points)
    {
        if (points.Count <= Limits.StrokePointsMaxCount)
            return [.. points];

        var thinned = new DrawnPoint[Limits.StrokePointsMaxCount];
        for (var i = 0; i < thinned.Length; i++)
            thinned[i] = points[i * (points.Count - 1) / (thinned.Length - 1)];
        return thinned;
    }
}
