using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Threading;
using Client.Application.Sessions.Hybrid;
using Client.Core.Sessions.Hybrid;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>Who draws, as the others see it.</summary>
internal sealed record Artist(int Id, string Name);

/// <summary>
/// Two viewers of the share, one of them the user of the lab, and a made-up network between them and the monitor.
/// UI thread.
/// </summary>
internal sealed class SampleDrawing : IDisposable
{
    // How uneven the delay is
    private const double Jitter = 0.3;
    private const int SharerId = 1;
    private static readonly TimeSpan FigureTime = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan FigurePause = TimeSpan.FromSeconds(2);

    private readonly Queue<Action> _onTheWay = new();
    private readonly HashSet<int> _forbidden = [];
    private readonly StrokeWriter _otherWriter;
    private readonly DispatcherTimer _otherHand = new() { Interval = TimeSpan.FromMilliseconds(10) };
    private long _lastArrival;
    private long _figureStartedAt;
    private int _figure;
    private bool _isDrawing;
    private Point _figureCenter;

    public SampleDrawing()
    {
        Watched = new StreamDrawingVM(Me.Id, false, part => Send(Me, part)) { OwnName = Me.Name };
        Shared = new StreamDrawingVM(SharerId, true, _ => { });
        _otherWriter = new StrokeWriter(part => Send(Other, part));
        ShowAccess();
        _otherHand.Tick += (_, _) => MoveOtherHand();
    }

    private static Artist Other { get; } = new(8, "PixelFox");

    public Artist Me { get; } = new(2, "Aurora");

    /// <summary>For the picture we watch, as a viewer has it.</summary>
    public StreamDrawingVM Watched { get; }

    /// <summary>For the monitor that is shared.</summary>
    public StreamDrawingVM Shared { get; }

    public TimeSpan Delay { get; set; }

    /// <summary>The one who shares lets the viewers draw.</summary>
    public bool IsAllowed
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            ShowAccess();
            AllowedChanged?.Invoke();
        }
    } = true;

    public bool IsOtherDrawing
    {
        get => _otherHand.IsEnabled;
        set
        {
            _otherHand.IsEnabled = value;
            if (!value && _isDrawing)
                _otherWriter.End();
            _isDrawing = false;
        }
    }

    /// <summary>The one who shares lets everybody draw or nobody, or has changed it for one viewer.</summary>
    public event Action? AllowedChanged;

    public bool IsForbidden(int viewerId) => _forbidden.Contains(viewerId);

    /// <summary>What the server will do: a forbidden viewer goes on drawing in vain, whatever their client lets them.</summary>
    public void Forbid(int viewerId, bool isForbidden)
    {
        if (!(isForbidden ? _forbidden.Add(viewerId) : _forbidden.Remove(viewerId)))
            return;

        if (isForbidden)
        {
            Shared.RemoveAuthor(viewerId);
            Watched.RemoveAuthor(viewerId);
        }

        ShowAccess();

        AllowedChanged?.Invoke();
    }

    private bool MayDraw(int viewerId) => IsAllowed && !IsForbidden(viewerId);

    private void ShowAccess()
    {
        Shared.SetOwn(true, IsAllowed);
        Watched.SetAccess(IsAllowed, IsForbidden(Me.Id));
    }

    // The writers send from a thread of their own
    private void Send(Artist author, ScreenStrokePart part) => Dispatcher.UIThread.Post(() => Deliver(() =>
    {
        if (!MayDraw(author.Id))
            return;

        Shared.Receive(author.Id, author.Name, part);
        // The other viewers see the line over the picture, which itself is without it
        if (author != Me)
            Watched.Receive(author.Id, author.Name, part);
    }));

    public void Dispose()
    {
        Watched.Dispose();
        _otherWriter.Dispose();
        _otherHand.Stop();
        _onTheWay.Clear();
    }

    // Late by an uneven time, but never out of order
    private void Deliver(Action arrive)
    {
        var delay = Delay * (1 + (Random.Shared.NextDouble() * 2 - 1) * Jitter);
        var arrival = Math.Max(_lastArrival, Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency));
        _lastArrival = arrival;
        _onTheWay.Enqueue(arrive);

        DispatcherTimer.RunOnce(() =>
        {
            if (_onTheWay.TryDequeue(out var next))
                next();
        }, TimeSpan.FromSeconds(Math.Max(0, (arrival - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency)));
    }

    private void MoveOtherHand()
    {
        var time = Stopwatch.GetElapsedTime(_figureStartedAt);

        if (!_isDrawing)
        {
            if (time < FigureTime + FigurePause)
                return;

            _isDrawing = true;
            _figure++;
            _figureStartedAt = Stopwatch.GetTimestamp();
            _figureCenter = new Point(0.25 + Random.Shared.NextDouble() * 0.5, 0.25 + Random.Shared.NextDouble() * 0.5);
            _otherWriter.Begin();
            time = TimeSpan.Zero;
        }

        var share = Math.Min(1, time / FigureTime);
        var point = _figureCenter + (_figure % 2 == 0 ? Wave(share) : Circle(share));
        _otherWriter.Add(point.X, point.Y);

        if (share < 1)
            return;

        _isDrawing = false;
        _otherWriter.End();
    }

    // Round on a picture of 16:9
    private static Vector Circle(double share) =>
        new(Math.Cos(share * Math.Tau) * 0.09, Math.Sin(share * Math.Tau) * 0.16);

    private static Vector Wave(double share) => new((share - 0.5) * 0.4, Math.Sin(share * Math.Tau * 2) * 0.06);
}
