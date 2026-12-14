using System.Diagnostics;

namespace Client.Core.Media;

/// <summary>
/// Counters of a shown stream since it started.
/// </summary>
/// <param name="LateMs">
/// How much later than the fastest one the latest frame of the last couple of seconds arrived, by
/// their timestamps: near 0 for frames that come evenly, hundreds of ms for frames that the network
/// holds back and lets through in a bunch. 0 without timestamps.
/// </param>
/// <param name="RoomMs">How late a frame may be now and still be shown in time.</param>
/// <param name="WaitMs">How long a shown frame waited for its place on average, over the last second or so.</param>
/// <param name="RecentlyDropped">The frames dropped over the last second or so.</param>
/// <param name="Pace">How evenly the frames were shown over the last seconds; null before there are enough.</param>
public readonly record struct FrameStats(long Received, long Shown, long Dropped, double ReceivedPerSecond,
    double ShownPerSecond, double LateMs = 0, double RoomMs = 0, double WaitMs = 0, long RecentlyDropped = 0,
    FramePace? Pace = null);

/// <summary>
/// Decides which of the frames that arrived is shown on a refresh of the monitor.
/// </summary>
/// <remarks>
/// Frames arrive unevenly: the network and the decoder hold some of them back and let others
/// through in a bunch. Shown the moment they arrive, they stutter. The pacer instead places every
/// frame at its timestamp plus a delay: the smallest one seen lately between a timestamp and the
/// arrival of its frame (the fastest a frame made it), plus some room for the late ones. A frame is
/// shown on the first refresh at or after its place, one frame per refresh; only when more than two
/// are due at once are the oldest dropped. The room is fixed, or follows the network: a lost packet
/// that is sent again holds the picture for a round trip, so once frames are late again and again the
/// room grows to take them, and shrinks back slowly after a quiet while.
/// Without timestamps, or with the pacing off, the newest frame is shown.
/// Enqueue and pick may run on different threads.
/// </remarks>
public sealed class FramePacer<T> : IDisposable where T : class
{
    // How long the smallest delay is remembered: a slower network raises it after this long
    private static readonly long DelayWindowTicks = Stopwatch.Frequency * 2;

    // A timestamp that jumps by more than this, or back, starts the stream over
    private const long DiscontinuityNanoseconds = 1_000_000_000;

    /// <summary>
    /// The most frames that wait, whatever the room: a sender of textures made ahead needs to know. Enough
    /// for <see cref="MaxRoom"/> at 120 frames per second.
    /// </summary>
    public const int MaxQueued = 15;

    /// <summary>The room that follows the network is never smaller.</summary>
    public static readonly TimeSpan MinRoom = TimeSpan.FromMilliseconds(33);

    /// <summary>The room that follows the network is never larger.</summary>
    public static readonly TimeSpan MaxRoom = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// The least room that follows the network while the sound of the stream is heard. The sound comes out about
    /// 120 ms later than a picture shown without any room: NetEq holds 20-40 ms and the output 80 ms.
    /// </summary>
    public static readonly TimeSpan SoundRoom = MaxRoom;

    // Added to how late the latest frame was
    private static readonly long RoomMarginTicks = MillisecondsToTicks(8);

    // Late frames closer together than this came in one bunch
    private static readonly long LateEpisodeTicks = MillisecondsToTicks(200);

    // Lateness that does not come again within this long is a one-off and not worth a delay
    private static readonly long LateRepeatTicks = MillisecondsToTicks(10_000);

    // The room shrinks after this long without frames that need it, by this share of the time that passes
    private static readonly long RoomHoldTicks = MillisecondsToTicks(30_000);
    private const double RoomDecay = 0.005;

    // A room that frames came this close to is still needed
    private static readonly long RoomSpareTicks = MillisecondsToTicks(20);

    // A frame overdue by this much is given back even if nobody picks: the picture is not being drawn
    private static readonly long OverdueTicks = MillisecondsToTicks(50);

    // Frames due at once that are caught up with on later refreshes instead of being dropped
    private const int MaxBehind = 2;

    private readonly Action<T> _release;
    private readonly Lock _lock = new();
    private readonly Queue<Entry> _queue = new();

    // Smallest delays between timestamp and arrival, oldest first, with when each was seen
    private readonly LinkedList<(long Delay, long SeenAt)> _delays = new();

    private long _lastTimestamp = -1;
    private long _received;
    private long _shown;
    private long _dropped;

    // The latest frame of the last window, see FrameStats.LateMs
    private long _lateTicks;
    private long _lateSeenAt;

    // The room that follows the network
    private long _autoRoom = MillisecondsToTicks(MinRoom.TotalMilliseconds);
    private long _roomNeededAt;
    private long _roomUpdatedAt;
    private long _lateEpisodeAt = long.MinValue / 2;
    private bool _isLateAgain;

    private readonly Stopwatch _rateClock = Stopwatch.StartNew();
    private long _rateReceived;
    private long _rateShown;
    private double _receivedPerSecond;
    private double _shownPerSecond;
    private long _rateDropped;
    private long _recentlyDropped;

    // How long the frames shown since the rates were taken had waited
    private long _waitTicks;
    private double _waitMs;

    private readonly FramePaceMeter _pace = new();
    private FramePace? _lastPace;

    /// <param name="release">Gives a frame back that the pacer drops or still holds when disposed.</param>
    public FramePacer(Action<T> release)
    {
        _release = release;
    }

    /// <summary>Frames are placed by their timestamps; otherwise the newest one is always shown.</summary>
    public bool IsTimed { get; set; } = true;

    /// <summary>How late a frame may be and still be shown in time; null to follow the network.</summary>
    public TimeSpan? Room { get; set; }

    /// <summary>
    /// The sound of the stream is heard: the room that follows the network is at least <see cref="SoundRoom"/>, so
    /// that the sound does not lag behind the picture. A fixed <see cref="Room"/> stays as it is.
    /// </summary>
    public bool HasSound { get; set; }

    /// <summary>The time source in <see cref="Stopwatch"/> ticks; tests replace it to avoid wall-clock timing.</summary>
    public Func<long> Clock { get; init; } = Stopwatch.GetTimestamp;

    /// <summary>
    /// Takes a frame. The pacer owns it from now on and gives it back through the release callback
    /// unless <see cref="Pick"/> hands it out.
    /// </summary>
    /// <param name="timestamp">The timestamp of the frame in nanoseconds, or -1.</param>
    public void Enqueue(T frame, long timestamp)
    {
        var now = Clock();
        List<T>? dropped = null;

        lock (_lock)
        {
            _received++;

            if (timestamp < 0 || !IsTimed)
            {
                // Only the newest matters
                dropped = DrainLocked();
                _queue.Enqueue(new Entry(frame, -1, now, -1));
            }
            else
            {
                if (_lastTimestamp >= 0 &&
                    (timestamp <= _lastTimestamp || timestamp - _lastTimestamp > DiscontinuityNanoseconds))
                {
                    // The frames of the old timing have no place in the new one
                    dropped = DrainLocked();
                    _delays.Clear();
                    _lastTimestamp = -1;
                    _pace.Break();
                }

                // From the frame before it, shown or not: a dropped frame leaves a gap the source did not have
                var sourceInterval = _lastTimestamp >= 0 ? ToTicks(timestamp - _lastTimestamp) : -1;
                _lastTimestamp = timestamp;
                RememberDelay(ToTicks(timestamp), now);

                var lateness = now - ToTicks(timestamp) - _delays.First!.Value.Delay;
                RememberLateness(lateness, now);
                FollowNetwork(lateness, now);

                _queue.Enqueue(new Entry(frame, timestamp, now, sourceInterval));

                var overdue = now - _delays.First!.Value.Delay - RoomTicks - OverdueTicks;

                while (_queue.Count > MaxQueued || _queue.Count > 1 && ToTicks(_queue.Peek().Timestamp) < overdue)
                    (dropped ??= []).Add(_queue.Dequeue().Frame);
            }

            if (dropped != null)
                _dropped += dropped.Count;
        }

        if (dropped != null)
            foreach (var item in dropped)
                _release(item);
    }

    /// <summary>
    /// The frame to show on the refresh happening now, or null to keep the one on screen. The
    /// caller owns the frame it gets.
    /// </summary>
    public T? Pick()
    {
        var now = Clock();
        T? picked = null;
        var arrivedAt = now;
        var sourceInterval = -1L;
        List<T>? dropped = null;

        lock (_lock)
        {
            if (_queue.Count == 0)
                return null;

            if (!IsTimed || _queue.Peek().Timestamp < 0 || _delays.Count == 0)
            {
                while (_queue.Count > 1)
                    (dropped ??= []).Add(_queue.Dequeue().Frame);

                (picked, _, arrivedAt, sourceInterval) = _queue.Dequeue();
            }
            else
            {
                var delay = _delays.First!.Value.Delay + RoomTicks;
                var due = 0;

                foreach (var entry in _queue)
                {
                    if (ToTicks(entry.Timestamp) + delay > now)
                        break;

                    due++;
                }

                // A refresh that came late finds two frames due: the older is shown now and the newer on
                // the next refresh, which a monitor faster than the stream has to spare. Only further
                // behind than that are frames dropped, so the picture never lags by more than one
                while (due > MaxBehind)
                {
                    (dropped ??= []).Add(_queue.Dequeue().Frame);
                    due--;
                }

                if (due > 0)
                    (picked, _, arrivedAt, sourceInterval) = _queue.Dequeue();
            }

            if (picked != null)
            {
                _shown++;
                _waitTicks += Math.Max(0, now - arrivedAt);
                _pace.Add(now, sourceInterval);
            }

            if (dropped != null)
                _dropped += dropped.Count;
        }

        if (dropped != null)
            foreach (var item in dropped)
                _release(item);

        return picked;
    }

    /// <summary>Frames wait to be shown.</summary>
    public bool HasPending
    {
        get
        {
            lock (_lock)
                return _queue.Count > 0;
        }
    }

    public FrameStats Stats
    {
        get
        {
            lock (_lock)
            {
                var elapsed = _rateClock.Elapsed.TotalSeconds;

                // Rates over the last second or so
                if (elapsed >= 1)
                {
                    _receivedPerSecond = (_received - _rateReceived) / elapsed;
                    _shownPerSecond = (_shown - _rateShown) / elapsed;
                    _recentlyDropped = _dropped - _rateDropped;
                    _waitMs = _shown > _rateShown
                        ? _waitTicks * 1000.0 / Stopwatch.Frequency / (_shown - _rateShown)
                        : 0;
                    _waitTicks = 0;
                    _lastPace = _pace.Read(Clock());
                    _rateDropped = _dropped;
                    _rateReceived = _received;
                    _rateShown = _shown;
                    _rateClock.Restart();
                }

                var lateMs = Clock() - _lateSeenAt <= DelayWindowTicks
                    ? _lateTicks * 1000.0 / Stopwatch.Frequency
                    : 0;

                return new FrameStats(_received, _shown, _dropped, _receivedPerSecond, _shownPerSecond, lateMs,
                    IsTimed ? RoomTicks * 1000.0 / Stopwatch.Frequency : 0, _waitMs, _recentlyDropped, _lastPace);
            }
        }
    }

    /// <summary>
    /// Gives back the frames that wait and forgets the timing, as for a new stream.
    /// </summary>
    public void Reset()
    {
        List<T> dropped;

        lock (_lock)
        {
            dropped = DrainLocked();
            _queue.Clear();
            _delays.Clear();
            _lastTimestamp = -1;
            _lateTicks = 0;
            _autoRoom = MillisecondsToTicks(MinRoom.TotalMilliseconds);
            _lateEpisodeAt = long.MinValue / 2;
            _isLateAgain = false;
            _pace.Clear();
            _lastPace = null;
        }

        foreach (var item in dropped)
            _release(item);
    }

    public void Dispose() => Reset();

    private List<T> DrainLocked()
    {
        var frames = new List<T>(_queue.Count);

        while (_queue.Count > 0)
            frames.Add(_queue.Dequeue().Frame);

        return frames;
    }

    // Keeps the smallest delay of the window at the front: newer delays that are smaller make the
    // older, larger ones useless
    private void RememberDelay(long timestampTicks, long now)
    {
        var delay = now - timestampTicks;

        while (_delays.Last != null && _delays.Last.Value.Delay >= delay)
            _delays.RemoveLast();

        _delays.AddLast((delay, now));

        while (_delays.First != null && now - _delays.First.Value.SeenAt > DelayWindowTicks && _delays.Count > 1)
            _delays.RemoveFirst();
    }

    // The largest lateness of the window; a smaller one replaces it once it is older than the window
    private void RememberLateness(long lateness, long now)
    {
        if (lateness >= _lateTicks || now - _lateSeenAt > DelayWindowTicks)
        {
            _lateTicks = Math.Max(0, lateness);
            _lateSeenAt = now;
        }
    }

    private long RoomTicks => Room is { } room ? MillisecondsToTicks(room.TotalMilliseconds) : _autoRoom;

    // Grows the room for lateness that keeps coming back, at once; shrinks it slowly, so that the change of
    // pace is not seen
    private void FollowNetwork(long lateness, long now)
    {
        var min = MillisecondsToTicks((HasSound ? SoundRoom : MinRoom).TotalMilliseconds);
        var needed = Math.Min(lateness + RoomMarginTicks, MillisecondsToTicks(MaxRoom.TotalMilliseconds));

        if (needed > min && now - _lateEpisodeAt > LateEpisodeTicks)
        {
            _isLateAgain = now - _lateEpisodeAt <= LateRepeatTicks;
            _lateEpisodeAt = now;
        }

        if (needed > _autoRoom && _isLateAgain)
            _autoRoom = needed;

        _autoRoom = Math.Max(min, _autoRoom);

        if (needed > min && needed > _autoRoom - RoomSpareTicks)
            _roomNeededAt = now;
        else if (now - _roomNeededAt > RoomHoldTicks)
            _autoRoom = Math.Max(min, _autoRoom - (long)((now - _roomUpdatedAt) * RoomDecay));

        _roomUpdatedAt = now;
    }

    private static long MillisecondsToTicks(double milliseconds) => (long)(milliseconds * Stopwatch.Frequency / 1000);

    private static long ToTicks(long nanoseconds) => NanosecondsToTicks(nanoseconds);

    private static long NanosecondsToTicks(long nanoseconds) =>
        (long)(nanoseconds * (Stopwatch.Frequency / 1_000_000_000.0));

    private readonly record struct Entry(T Frame, long Timestamp, long ArrivedAt, long SourceInterval);
}
