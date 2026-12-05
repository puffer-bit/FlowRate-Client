using Client.Application.Sessions.Hybrid;
using Client.Core.Media;
using Shared.Models.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class HiddenVideoPausesTests
{
    private readonly ManualTime _time = new();
    private readonly List<(int UserId, MediaSourceType SourceType, VideoPause Pause)> _applied = [];
    private readonly HiddenVideoPauses _pauses;

    public HiddenVideoPausesTests()
    {
        _pauses = new HiddenVideoPauses((userId, source, pause) => _applied.Add((userId, source, pause)), _time);
    }

    [Fact]
    public void AVideoNobodyToldAboutIsNotPaused()
    {
        Assert.Equal(VideoPause.None, _pauses.Get(1, MediaSourceType.Screen));

        _pauses.SetShown(1, MediaSourceType.Screen, true);

        Assert.Empty(_applied);
    }

    [Fact]
    public void AHiddenVideoStopsBeingDrawnAtOnceAndDecodedAfterTheDelay()
    {
        _pauses.SetShown(1, MediaSourceType.Screen, false);

        Assert.Equal([(1, MediaSourceType.Screen, VideoPause.Render)], _applied);

        _time.Advance(HiddenVideoPauses.DefaultDecodeStopDelay - TimeSpan.FromSeconds(1));
        Assert.Equal(VideoPause.Render, _pauses.Get(1, MediaSourceType.Screen));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(VideoPause.Decode, _pauses.Get(1, MediaSourceType.Screen));
        Assert.Equal((1, MediaSourceType.Screen, VideoPause.Decode), _applied[^1]);
    }

    [Fact]
    public void AVideoShownBeforeTheDelayIsNeverStoppedDecoding()
    {
        _pauses.SetShown(1, MediaSourceType.Screen, false);
        _time.Advance(TimeSpan.FromSeconds(10));
        _pauses.SetShown(1, MediaSourceType.Screen, true);
        _time.Advance(HiddenVideoPauses.DefaultDecodeStopDelay);

        Assert.Equal(
            [(1, MediaSourceType.Screen, VideoPause.Render), (1, MediaSourceType.Screen, VideoPause.None)],
            _applied);
    }

    [Fact]
    public void HidingAgainStartsTheDelayAnew()
    {
        _pauses.SetShown(1, MediaSourceType.Screen, false);
        _time.Advance(TimeSpan.FromSeconds(50));
        _pauses.SetShown(1, MediaSourceType.Screen, true);
        _pauses.SetShown(1, MediaSourceType.Screen, false);
        _time.Advance(TimeSpan.FromSeconds(50));

        Assert.Equal(VideoPause.Render, _pauses.Get(1, MediaSourceType.Screen));
    }

    [Fact]
    public void TellingTheSameStateTwiceChangesNothing()
    {
        _pauses.SetShown(1, MediaSourceType.Camera, false);
        _pauses.SetShown(1, MediaSourceType.Camera, false);

        Assert.Single(_applied);
    }

    [Fact]
    public void SourcesOfOneUserArePausedApart()
    {
        _pauses.SetShown(1, MediaSourceType.Screen, false);

        Assert.Equal(VideoPause.None, _pauses.Get(1, MediaSourceType.Camera));
    }

    [Fact]
    public void WithoutADelayAHiddenVideoIsDecodedForAsLongAsItIsHidden()
    {
        _pauses.DecodeStopDelay = null;
        _pauses.SetShown(1, MediaSourceType.Screen, false);
        _time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(VideoPause.Render, _pauses.Get(1, MediaSourceType.Screen));
    }

    [Fact]
    public void AShorterDelayAppliesFromTheMomentTheVideoWasHidden()
    {
        _pauses.SetShown(1, MediaSourceType.Screen, false);
        _time.Advance(TimeSpan.FromSeconds(40));

        _pauses.DecodeStopDelay = TimeSpan.FromSeconds(30);

        Assert.Equal(VideoPause.Decode, _pauses.Get(1, MediaSourceType.Screen));
    }

    [Fact]
    public void AVideoThatStoppedBeingDecodedStaysSoWhenTheDelayChanges()
    {
        _pauses.SetShown(1, MediaSourceType.Screen, false);
        _time.Advance(HiddenVideoPauses.DefaultDecodeStopDelay);
        var applied = _applied.Count;

        _pauses.DecodeStopDelay = TimeSpan.FromMinutes(5);
        _pauses.DecodeStopDelay = null;

        Assert.Equal(VideoPause.Decode, _pauses.Get(1, MediaSourceType.Screen));
        Assert.Equal(applied, _applied.Count);
    }

    [Fact]
    public void ALongerDelayWaitsForItsOwnEnd()
    {
        _pauses.SetShown(1, MediaSourceType.Screen, false);
        _time.Advance(TimeSpan.FromSeconds(30));
        _pauses.DecodeStopDelay = TimeSpan.FromMinutes(5);

        // The timer of the old delay must not stop it
        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(VideoPause.Render, _pauses.Get(1, MediaSourceType.Screen));

        _time.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(VideoPause.Decode, _pauses.Get(1, MediaSourceType.Screen));
    }

    [Fact]
    public void TheSnapshotHasEveryPausedVideo()
    {
        _pauses.SetShown(1, MediaSourceType.Screen, false);
        _pauses.SetShown(2, MediaSourceType.Camera, false);
        _time.Advance(HiddenVideoPauses.DefaultDecodeStopDelay);
        _pauses.SetShown(3, MediaSourceType.Screen, false);

        Assert.Equal(
            [(1, MediaSourceType.Screen, VideoPause.Decode), (2, MediaSourceType.Camera, VideoPause.Decode),
                (3, MediaSourceType.Screen, VideoPause.Render)],
            _pauses.Snapshot().OrderBy(entry => entry.UserId));
    }

    [Fact]
    public void NothingIsAppliedAfterDispose()
    {
        _pauses.SetShown(1, MediaSourceType.Screen, false);
        _pauses.Dispose();
        _time.Advance(HiddenVideoPauses.DefaultDecodeStopDelay);
        _pauses.SetShown(2, MediaSourceType.Screen, false);

        Assert.Single(_applied);
    }

    /// <summary>A clock that only moves when told, with timers that fire as it passes them.</summary>
    internal sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _now += by.Ticks;

            foreach (var timer in _timers.ToList())
                timer.FireIfDue(_now);
        }

        internal sealed class ManualTimer(ManualTime time, TimerCallback callback, object? state) : ITimer
        {
            private long? _due;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : time._now + dueTime.Ticks;
                return true;
            }

            public void FireIfDue(long now)
            {
                if (_due is not { } due || due > now)
                    return;

                _due = null;
                callback(state);
            }

            public void Dispose()
            {
                _due = null;
                time._timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
