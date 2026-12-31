using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using Client.Views.Overlay;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>Who draws, as the others see it.</summary>
internal sealed record Artist(int Id, string Name, Color Color);

/// <summary>Collects the points of the line being drawn and sends them in parts, not one by one. UI thread.</summary>
internal sealed class StrokeSender
{
    private readonly Artist _artist;
    private readonly Action<StrokePart> _send;
    private readonly List<StrokePoint> _pending = [];
    private readonly DispatcherTimer _flush = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private Guid _strokeId;

    public StrokeSender(Artist artist, Action<StrokePart> send)
    {
        _artist = artist;
        _send = send;
        _flush.Tick += (_, _) => Flush();
    }

    public void Begin()
    {
        _strokeId = Guid.NewGuid();
        _flush.Start();
    }

    /// <returns>The same point for the picture of the author, who does not wait for anything.</returns>
    public StrokePart Add(Point position)
    {
        var point = new StrokePoint(position, Stopwatch.GetElapsedTime(0));
        _pending.Add(point);
        return Part([point]);
    }

    public void End()
    {
        _flush.Stop();
        Flush();
    }

    private void Flush()
    {
        if (_pending.Count == 0)
            return;

        _send(Part([.. _pending]));
        _pending.Clear();
    }

    private StrokePart Part(IReadOnlyList<StrokePoint> points) =>
        new(_strokeId, _artist.Id, _artist.Name, _artist.Color, points);
}
