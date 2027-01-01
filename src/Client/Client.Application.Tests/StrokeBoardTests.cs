using Avalonia;
using Avalonia.Media;
using Client.Avalonia.Controls.Drawing;
using Xunit;

namespace Client.Application.Tests;

/// <summary>The lines come from other people over the network, so the board trusts nothing in them.</summary>
public sealed class StrokeBoardTests
{
    private readonly ManualTime _time = new();
    private readonly StrokeBoard _board;

    public StrokeBoardTests() => _board = new StrokeBoard(_time);

    [Fact]
    public void PointsAreKeptInsideThePicture()
    {
        _board.Add(Part(NextId(), 1, new Point(-3, 0.5), new Point(double.NaN, 0), new Point(0.2, 7)));

        Assert.Equal([new Point(0, 0.5), new Point(0.2, 1)],
            Assert.Single(_board.Strokes).Points.Select(point => point.Position));
    }

    [Fact]
    public void PartWithoutUsablePointsAddsNothing()
    {
        _board.Add(Part(NextId(), 1, new Point(double.PositiveInfinity, 0)));

        Assert.Empty(_board.Strokes);
    }

    [Fact]
    public void NobodyContinuesTheLineOfAnother()
    {
        var id = NextId();
        _board.Add(Part(id, 1, new Point(0, 0)));
        _board.Add(Part(id, 1, new Point(0.1, 0)));
        _board.Add(Part(id, 2, new Point(0.2, 0)));

        Assert.Equal([2, 1], _board.Strokes.Select(stroke => stroke.Points.Count));
    }

    [Fact]
    public void AuthorWithTooManyLinesLosesTheOldestOfTheirOwn()
    {
        var other = NextId();
        _board.Add(Part(other, 2, new Point(0, 0)));
        var ids = Enumerable.Range(0, 13).Select(_ => NextId()).ToList();
        ids.ForEach(id => _board.Add(Part(id, 1, new Point(0, 0))));

        Assert.Equal([other, .. ids.Skip(1)], _board.Strokes.Select(stroke => stroke.Id));
    }

    [Fact]
    public void RemovingAnAuthorLeavesTheLinesOfTheOthers()
    {
        var other = NextId();
        _board.Add(Part(NextId(), 1, new Point(0, 0)));
        _board.Add(Part(other, 2, new Point(0, 0)));
        _board.Add(Part(NextId(), 1, new Point(0, 0)));

        _board.RemoveAuthor(1);

        Assert.Equal(other, Assert.Single(_board.Strokes).Id);
    }

    [Fact]
    public void LongLineLosesItsBeginning()
    {
        _board.Add(Part(NextId(), 1, [.. Enumerable.Range(0, 3005).Select(i => new Point(i / 4000.0, 0))]));

        var points = Assert.Single(_board.Strokes).Points;
        Assert.Equal(3000, points.Count);
        Assert.Equal(5 / 4000.0, points[0].Position.X);
    }

    [Fact]
    public void LineOfAnotherGrowsAtThePaceItWasDrawn()
    {
        _board.Add(Part(NextId(), 1, new Point(0, 0), new Point(0.1, 0), new Point(0.2, 0)));
        var stroke = Assert.Single(_board.Strokes);

        Assert.Equal(TimeSpan.Zero, _board.Advance());
        Assert.Equal(0, stroke.ShownCount);

        // The reserve of 60 ms, then a point every 10
        _time.Pass(60);
        _board.Advance();
        Assert.Equal(1, stroke.ShownCount);

        _time.Pass(20);
        _board.Advance();
        Assert.Equal(3, stroke.ShownCount);
    }

    [Fact]
    public void OwnLineIsShownAtOnce()
    {
        _board.Add(Part(NextId(), 1, new Point(0, 0), new Point(0.1, 0)), isOwn: true);
        _board.Advance();

        Assert.Equal(2, Assert.Single(_board.Strokes).ShownCount);
    }

    [Fact]
    public void LineThatJustStaysAsksForNoFramesAndThenFadesAway()
    {
        _board.Add(Part(NextId(), 1, new Point(0, 0)), isOwn: true);

        Assert.Equal(TimeSpan.FromSeconds(4), _board.Advance());

        _time.Pass(4400);
        Assert.Equal(TimeSpan.Zero, _board.Advance());
        Assert.Equal(0.5, Assert.Single(_board.Strokes).Opacity, 3);

        _time.Pass(400);
        Assert.Null(_board.Advance());
        Assert.Empty(_board.Strokes);
    }

    private static int _lastId;

    private static int NextId() => Interlocked.Increment(ref _lastId);

    // A point every 10 ms
    private static StrokePart Part(int id, int author, params Point[] points) => new(id, author, "Somebody", Colors.Red,
        [.. points.Select((point, index) => new StrokePoint(point, TimeSpan.FromMilliseconds(index * 10)))]);

    private sealed class ManualTime : TimeProvider
    {
        private long _milliseconds;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => _milliseconds;

        public void Pass(int milliseconds) => _milliseconds += milliseconds;
    }
}
