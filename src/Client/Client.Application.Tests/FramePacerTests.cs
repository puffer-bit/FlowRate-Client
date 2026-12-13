using System.Diagnostics;
using Client.Core.Media;
using Xunit;

namespace Client.Application.Tests;

public class FramePacerTests
{
    private const long Frame144 = 1_000_000_000 / 144;

    private readonly List<string> _released = [];

    // A manual clock: wall-clock spinning made the timing assertions fail on busy CI runners
    private long _now = Stopwatch.GetTimestamp();

    private FramePacer<string> CreatePacer(bool isTimed = true, int? roomMs = null) =>
        new(_released.Add) { IsTimed = isTimed, Room = roomMs is { } room ? TimeSpan.FromMilliseconds(room) : null, Clock = () => _now };

    [Fact]
    public void UntimedShowsTheNewestAndReleasesTheRest()
    {
        using var pacer = CreatePacer(isTimed: false);

        pacer.Enqueue("a", 0);
        pacer.Enqueue("b", Frame144);
        pacer.Enqueue("c", 2 * Frame144);

        Assert.Equal("c", pacer.Pick());
        Assert.Null(pacer.Pick());
        Assert.Equal(["a", "b"], _released);

        var stats = pacer.Stats;
        Assert.Equal(3, stats.Received);
        Assert.Equal(1, stats.Shown);
        Assert.Equal(2, stats.Dropped);
    }

    [Fact]
    public void FramesWithoutTimestampsAreShownAsTheyCome()
    {
        using var pacer = CreatePacer();

        pacer.Enqueue("a", -1);
        Assert.Equal("a", pacer.Pick());

        pacer.Enqueue("b", -1);
        Assert.Equal("b", pacer.Pick());
        Assert.Empty(_released);
    }

    [Fact]
    public void TimedFrameWaitsForItsPlace()
    {
        // Nothing that just arrived is due yet
        using var pacer = CreatePacer(roomMs: 100);

        pacer.Enqueue("a", 0);
        pacer.Enqueue("b", Frame144);

        Assert.Null(pacer.Pick());
        Assert.True(pacer.HasPending);
    }

    [Fact]
    public void TimedFramesComeOutInOrderOnceDue()
    {
        using var pacer = CreatePacer(roomMs: 7);

        // Frames that arrive as fast as their timestamps go are due one interval after arriving
        for (var index = 0; index < 4; index++)
        {
            pacer.Enqueue($"f{index}", index * Frame144);
            SpinFor(Frame144);
        }

        SpinFor(3 * Frame144);

        var shown = new List<string>();
        while (pacer.Pick() is { } frame)
            shown.Add(frame);

        // Four due at once: the two oldest are dropped, the other two shown on consecutive picks
        Assert.Equal(["f2", "f3"], shown);
        Assert.Equal(4, pacer.Stats.Received);
        Assert.Equal(pacer.Stats.Received, pacer.Stats.Shown + pacer.Stats.Dropped);
    }

    [Fact]
    public void TwoDueFramesAreBothShownOneAfterTheOther()
    {
        using var pacer = CreatePacer(roomMs: 7);

        pacer.Enqueue("a", 0);
        SpinFor(Frame144);
        pacer.Enqueue("b", Frame144);

        // A refresh that came late finds both due
        SpinFor(3 * Frame144);

        Assert.Equal("a", pacer.Pick());
        Assert.Equal("b", pacer.Pick());
        Assert.Equal(0, pacer.Stats.Dropped);
    }

    [Fact]
    public void QueueCannotGrowWhenNobodyPicks()
    {
        using var pacer = CreatePacer(roomMs: 100);

        for (var index = 0; index < 40; index++)
        {
            pacer.Enqueue($"f{index}", index * Frame144);
            SpinFor(Frame144);
        }

        // The oldest are given back
        Assert.Equal(40 - FramePacer<string>.MaxQueued, _released.Count);
        Assert.Equal("f0", _released[0]);
    }

    [Fact]
    public void JumpBackStartsTheTimingOver()
    {
        using var pacer = CreatePacer(roomMs: 7);

        pacer.Enqueue("a", 5_000_000_000);
        SpinFor(2 * Frame144);
        Assert.Equal("a", pacer.Pick());

        // A new stream starts from zero; it must not wait five seconds
        pacer.Enqueue("b", 0);
        SpinFor(2 * Frame144);
        Assert.Equal("b", pacer.Pick());
    }

    [Fact]
    public void ResetGivesBackWhatWaits()
    {
        var pacer = CreatePacer(roomMs: 100);

        pacer.Enqueue("a", 0);
        pacer.Enqueue("b", Frame144);
        pacer.Reset();

        Assert.Equal(["a", "b"], _released);
        Assert.False(pacer.HasPending);
    }

    [Fact]
    public void FramesThatComeOnTimeAreNotLate()
    {
        using var pacer = CreatePacer();

        pacer.Enqueue("a", 0);
        SpinFor(20_000_000);
        pacer.Enqueue("b", 20_000_000);

        Assert.InRange(pacer.Stats.LateMs, 0, 15);
    }

    [Fact]
    public void AFrameHeldBackIsAsLateAsItWaited()
    {
        using var pacer = CreatePacer();

        // The second frame was due 10 ms after the first and came 150 ms after it
        pacer.Enqueue("a", 0);
        SpinFor(150_000_000);
        pacer.Enqueue("b", 10_000_000);

        Assert.InRange(pacer.Stats.LateMs, 130, 1000);
    }

    [Fact]
    public void FramesWithoutTimestampsAreNeverLate()
    {
        using var pacer = CreatePacer();

        pacer.Enqueue("a", -1);
        SpinFor(50_000_000);
        pacer.Enqueue("b", -1);

        Assert.Equal(0, pacer.Stats.LateMs);
    }

    [Fact]
    public void RoomStaysSmallForASingleLateBunch()
    {
        using var pacer = CreatePacer();

        Play(pacer, seconds: 20, lateEvery: int.MaxValue, lateAt: 300);

        Assert.Equal(33, pacer.Stats.RoomMs, 1.0);
    }

    [Fact]
    public void RoomGrowsWithRepeatedLatenessAndThenNothingIsDropped()
    {
        using var pacer = CreatePacer();

        Play(pacer, seconds: 5, lateEvery: 60);
        Assert.InRange(pacer.Stats.RoomMs, 80, 100);

        var dropped = pacer.Stats.Dropped;
        Play(pacer, seconds: 10, lateEvery: 60);

        Assert.Equal(dropped, pacer.Stats.Dropped);
    }

    [Fact]
    public void RoomShrinksBackAfterAQuietWhile()
    {
        using var pacer = CreatePacer();

        Play(pacer, seconds: 5, lateEvery: 60);
        Play(pacer, seconds: 20, lateEvery: int.MaxValue);
        Assert.InRange(pacer.Stats.RoomMs, 80, 100);

        Play(pacer, seconds: 40, lateEvery: int.MaxValue);
        Assert.Equal(33, pacer.Stats.RoomMs, 1.0);
    }

    [Fact]
    public void FixedRoomDoesNotFollowTheNetwork()
    {
        using var pacer = CreatePacer(roomMs: 66);

        Play(pacer, seconds: 5, lateEvery: 60);

        Assert.Equal(66, pacer.Stats.RoomMs, 1.0);
    }

    [Fact]
    public void PictureWithSoundWaitsForItAndCatchesUpSlowlyOnceItIsSilenced()
    {
        using var pacer = CreatePacer();

        pacer.HasSound = true;
        Play(pacer, seconds: 40, lateEvery: int.MaxValue);
        Assert.Equal(100, pacer.Stats.RoomMs, 1.0);

        var dropped = pacer.Stats.Dropped;
        pacer.HasSound = false;
        Play(pacer, seconds: 5, lateEvery: int.MaxValue);
        Assert.InRange(pacer.Stats.RoomMs, 60, 90);
        Play(pacer, seconds: 15, lateEvery: int.MaxValue);

        Assert.Equal(33, pacer.Stats.RoomMs, 1.0);
        Assert.Equal(dropped, pacer.Stats.Dropped);
    }

    [Fact]
    public void FixedRoomStaysWithSound()
    {
        using var pacer = CreatePacer(roomMs: 66);

        pacer.HasSound = true;
        Play(pacer, seconds: 5, lateEvery: int.MaxValue);

        Assert.Equal(66, pacer.Stats.RoomMs, 1.0);
    }

    private long _frame;

    // 60 frames per second on a screen of 120 Hz. Every so many frames the network holds the picture for
    // 80 ms, as for a packet sent again, and then lets the held frames through at once
    private void Play(FramePacer<string> pacer, int seconds, int lateEvery, int lateAt = -1)
    {
        const long refresh = 1_000_000_000 / 120;
        var held = new List<long>();

        for (var tick = 0; tick < seconds * 120; tick++)
        {
            if (tick % 2 == 0)
            {
                var frame = tick / 2;
                held.Add(_frame++ * 2 * refresh);

                if (!(frame % lateEvery is >= 1 and <= 5 && lateEvery != int.MaxValue) &&
                    !(lateAt >= 0 && frame >= lateAt && frame < lateAt + 5))
                {
                    foreach (var timestamp in held)
                        pacer.Enqueue("f", timestamp);

                    held.Clear();
                }
            }

            pacer.Pick();
            SpinFor(refresh);
        }
    }

    private void SpinFor(long nanoseconds) =>
        _now += (long)(nanoseconds * (Stopwatch.Frequency / 1e9));
}
