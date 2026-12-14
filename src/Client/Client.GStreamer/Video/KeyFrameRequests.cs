using System.Diagnostics;

namespace Client.GStreamer.Video;

/// <summary>Decides when a requested keyframe is made. Not thread-safe, but for <see cref="IsDeferred"/>.</summary>
/// <remarks>
/// <para>
/// Keyframes are made only when asked for: a keyframe every 2 s on top of that was a burst every 2 s,
/// which lost packets on a slow uplink, and each loss brought a PLI and one more keyframe.
/// </para>
/// <para>
/// The SFU repeats a request until the keyframe reaches it, and every viewer whose picture broke asks as
/// well. Each one answered at once made dozens of keyframes a second (49 PLI in two seconds), and the
/// bursts of those big frames lost the packets that asked for more. So a request while one is on its way
/// is left out, and one that comes this soon after a keyframe waits until <see cref="MinSpacing"/> has
/// passed: that keyframe may be the one that was lost, or came before a new viewer.
/// </para>
/// </remarks>
/// <param name="ask">Asks the encoder for a keyframe.</param>
internal sealed class KeyFrameRequests(Action ask)
{
    private static readonly TimeSpan MinSpacing = TimeSpan.FromMilliseconds(500);

    // Stopwatch timestamps; 0 for none
    private long _lastMade;
    private long _asked;
    private volatile bool _isDeferred;

    private int _requests;
    private int _merged;
    private int _unasked;

    /// <summary>A request waits for the spacing, see <see cref="RetryDeferred"/>.</summary>
    public bool IsDeferred => _isDeferred;

    /// <param name="isUrgent">Asks the encoder whatever came before.</param>
    public void Request(bool isUrgent)
    {
        _requests++;

        if (!isUrgent)
        {
            // The one asked for answers this request too
            if (IsRecent(_asked))
            {
                _merged++;
                return;
            }

            if (IsRecent(_lastMade))
            {
                if (_isDeferred)
                    _merged++;

                _isDeferred = true;
                return;
            }
        }

        Ask();
    }

    /// <summary>Makes the deferred request once the spacing has passed. Called with every other frame.</summary>
    public void RetryDeferred()
    {
        if (_isDeferred && !IsRecent(_lastMade))
            Ask();
    }

    /// <summary>Notes a keyframe the encoder put out.</summary>
    /// <returns>
    /// Whether it was asked for, or starts the stream. Otherwise the encoder made it by itself (its own
    /// GOP, a new bitrate, a new picture size): a burst no viewer needed.
    /// </returns>
    public bool OnMade()
    {
        var isExpected = _asked != 0 || _lastMade == 0;

        if (!isExpected)
            _unasked++;

        _lastMade = Stopwatch.GetTimestamp();
        _asked = 0;

        return isExpected;
    }

    /// <summary>The requests, the ones merged into another and the keyframes nobody asked for since the previous take.</summary>
    public (int Requests, int Merged, int Unasked) Take()
    {
        var counts = (_requests, _merged, _unasked);
        (_requests, _merged, _unasked) = (0, 0, 0);

        return counts;
    }

    private void Ask()
    {
        _isDeferred = false;
        _asked = Stopwatch.GetTimestamp();
        ask();
    }

    private static bool IsRecent(long timestamp) =>
        timestamp != 0 && Stopwatch.GetElapsedTime(timestamp) < MinSpacing;
}
