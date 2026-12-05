using Client.Core.Media;
using Shared.Models.Media;

namespace Client.Application.Sessions.Hybrid;

/// <summary>
/// Pauses the videos nobody sees, in two steps: a video that is hidden stops being drawn at once
/// (<see cref="VideoPause.Render"/>), which costs nothing to undo; one that stays hidden for
/// <see cref="DecodeStopDelay"/> stops being decoded as well (<see cref="VideoPause.Decode"/>), which
/// takes a keyframe to undo. A video nobody said anything about is not paused.
/// </summary>
/// <remarks>
/// Every change is told to <c>apply</c> under a lock of its own, in the order it happens: on the thread
/// that changed it, or on a timer thread for the second step.
/// </remarks>
public sealed class HiddenVideoPauses : IDisposable
{
    /// <summary>How long a video stays hidden before it stops being decoded, unless told otherwise.</summary>
    public static readonly TimeSpan DefaultDecodeStopDelay = TimeSpan.FromMinutes(1);

    private readonly Action<int, MediaSourceType, VideoPause> _apply;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly Dictionary<(int UserId, MediaSourceType SourceType), Hidden> _hidden = [];
    private bool _isDisposed;

    /// <param name="apply">Pauses a video or brings it back.</param>
    public HiddenVideoPauses(Action<int, MediaSourceType, VideoPause> apply, TimeProvider? time = null)
    {
        _apply = apply;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// How long a hidden video is still decoded; null decodes it for as long as it is hidden. A change
    /// applies to the videos hidden now as well, from the moment each was hidden; one that already stopped
    /// being decoded stays so.
    /// </summary>
    public TimeSpan? DecodeStopDelay
    {
        get
        {
            lock (_lock)
                return _decodeStopDelay;
        }
        set
        {
            lock (_lock)
            {
                if (_decodeStopDelay == value)
                    return;

                _decodeStopDelay = value;

                if (_isDisposed)
                    return;

                foreach (var (key, hidden) in _hidden)
                    Schedule(key, hidden);
            }
        }
    }

    private TimeSpan? _decodeStopDelay = DefaultDecodeStopDelay;

    /// <summary>Tells whether a video can be seen now.</summary>
    public void SetShown(int userId, MediaSourceType sourceType, bool isShown)
    {
        var key = (userId, sourceType);

        lock (_lock)
        {
            if (_isDisposed)
                return;

            if (isShown)
            {
                if (!_hidden.Remove(key, out var hidden))
                    return;

                hidden.Timer?.Dispose();
                _apply(userId, sourceType, VideoPause.None);
                return;
            }

            if (_hidden.ContainsKey(key))
                return;

            var added = new Hidden(_time.GetTimestamp());
            _hidden[key] = added;
            _apply(userId, sourceType, VideoPause.Render);
            Schedule(key, added);
        }
    }

    /// <summary>How far the video is paused now.</summary>
    public VideoPause Get(int userId, MediaSourceType sourceType)
    {
        lock (_lock)
            return _hidden.TryGetValue((userId, sourceType), out var hidden) ? hidden.Pause : VideoPause.None;
    }

    /// <summary>Every video that is paused now, to tell a transport made anew.</summary>
    public IReadOnlyList<(int UserId, MediaSourceType SourceType, VideoPause Pause)> Snapshot()
    {
        lock (_lock)
            return _hidden.Select(entry => (entry.Key.UserId, entry.Key.SourceType, entry.Value.Pause)).ToList();
    }

    // Under the lock
    private void Schedule((int UserId, MediaSourceType SourceType) key, Hidden hidden)
    {
        hidden.Timer?.Dispose();
        hidden.Timer = null;
        var generation = ++hidden.Generation;

        // A video that stopped being decoded stays so until it is shown: decoding it again for nothing
        // would cost everyone who watches it a keyframe
        if (hidden.Pause == VideoPause.Decode || _decodeStopDelay is not { } delay)
            return;

        var left = delay - _time.GetElapsedTime(hidden.Since);

        if (left <= TimeSpan.Zero)
        {
            StopDecoding(key, hidden);
            return;
        }

        hidden.Timer = _time.CreateTimer(_ =>
        {
            lock (_lock)
            {
                // Shown meanwhile, hidden anew, or scheduled again for another delay
                if (!_isDisposed && _hidden.TryGetValue(key, out var current) && ReferenceEquals(current, hidden) &&
                    hidden.Generation == generation)
                    StopDecoding(key, hidden);
            }
        }, null, left, Timeout.InfiniteTimeSpan);
    }

    // Under the lock
    private void StopDecoding((int UserId, MediaSourceType SourceType) key, Hidden hidden)
    {
        hidden.Timer?.Dispose();
        hidden.Timer = null;

        if (hidden.Pause == VideoPause.Decode)
            return;

        hidden.Pause = VideoPause.Decode;
        _apply(key.UserId, key.SourceType, VideoPause.Decode);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;

            foreach (var hidden in _hidden.Values)
                hidden.Timer?.Dispose();

            _hidden.Clear();
        }
    }

    private sealed class Hidden(long since)
    {
        public long Since { get; } = since;
        public VideoPause Pause { get; set; } = VideoPause.Render;
        public ITimer? Timer { get; set; }

        // Tells a timer that fired late from the one that is current
        public int Generation { get; set; }
    }
}
