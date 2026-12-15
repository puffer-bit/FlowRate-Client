using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Shared.Models.Media;

namespace Client.Analyzers.Streams;

/// <summary>
/// Tells what is wrong with a stream: a watched one from the readings of the transport statistics and the frames
/// its picture got meanwhile (<see cref="Update"/>), and both a watched one and our own from what was measured of
/// its media (<see cref="UpdatePerf"/>). Both the badges over the picture and its statistics show these issues.
/// </summary>
/// <remarks>
/// An issue of the transport is raised with the first reading that shows it, as a reading already covers a couple
/// of seconds. A window of the media may be half a second, so its issues need two in a row. Every issue is kept
/// until two readings in a row show it no more, so a badge does not blink with every burst.
/// </remarks>
public sealed class StreamHealthAnalyzer
{
    // A stream that has just started may have nothing to show yet
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(4);
    private const int ClearReadings = 2;

    // The windows of the media may be far shorter than the readings of the transport
    private static readonly TimeSpan PerfClearTime = TimeSpan.FromSeconds(3);

    // The media is not measured any more, as with its statistics switched off: nothing is known of it
    private static readonly TimeSpan PerfExpiry = TimeSpan.FromSeconds(10);

    // Fewer pictures in a second tell nothing about the encoder
    private const double MinEncodedPerSecond = 10;

    // The sound of a still screen may be a few packets, where one lost is a large share
    private const long MinAudioPackets = 10;

    // Fewer frames tell nothing about the drawing
    private const long MinFramesForDrops = 10;

    // Drops while a frame came this much later than the fastest one, and later than this many frames,
    // are the network's: the picture waits only a couple of frames, and the renderer keeps up with far
    // more than a stream sends
    private const double BurstyLateMs = 60;
    private const double BurstyLateFrames = 4;

    private readonly int _userId;
    private readonly MediaSourceType _sourceType;
    private readonly TimeSpan _startedAt;
    private readonly bool _isOwn;
    private readonly Dictionary<StreamIssueKind, Tracked> _tracked = [];

    private TimeSpan _previousAt;
    private FrameStats? _previousFrames;

    // The kinds the last window of the media showed, and when it came
    private HashSet<StreamIssueKind> _previousPerf = [];
    private TimeSpan _perfAt;

    public IReadOnlyList<StreamIssue> Issues { get; private set; } = [];

    /// <param name="userId">The user who shares the screen.</param>
    /// <param name="startedAt">When watching started, on the clock the readings are timed with.</param>
    /// <param name="isOwn">We show the stream: nothing of it is received, so only its media tells how it fares.</param>
    public StreamHealthAnalyzer(int userId, TimeSpan startedAt, MediaSourceType sourceType = MediaSourceType.Screen,
        bool isOwn = false)
    {
        _isOwn = isOwn;
        _userId = userId;
        _sourceType = sourceType;
        _startedAt = startedAt;
        _previousAt = startedAt;
    }

    /// <param name="frames">The counters of the picture now, or null while it is not drawn.</param>
    /// <param name="isAudioExpected">The screen is shared with its sound.</param>
    /// <param name="now">The time of the reading.</param>
    /// <returns>The issues changed.</returns>
    public bool Update(TransportStatsSample sample, FrameStats? frames, bool isAudioExpected, TimeSpan now)
    {
        var found = _isOwn ? [] : Detect(sample, frames, isAudioExpected, now);

        Track(found, isPerf: false, since: _previousAt, now);

        if (now - _perfAt > PerfExpiry)
            RemoveWhere(tracked => tracked.IsPerf);

        _previousAt = now;
        _previousFrames = frames;

        return Publish();
    }

    /// <summary>Takes a window of what was measured of the media of the stream.</summary>
    /// <param name="stream">Null while nothing of it is measured.</param>
    /// <param name="now">The time of the reading, on the clock of <see cref="Update"/>.</param>
    /// <returns>The issues changed.</returns>
    public bool UpdatePerf(StreamPerf? stream, NetworkPerf? network, TimeSpan now)
    {
        var found = DetectPerf(stream, network);
        var kinds = found.Select(issue => issue.Kind).ToHashSet();

        // Two windows in a row
        found.RemoveAll(issue => !_previousPerf.Contains(issue.Kind) && !_tracked.ContainsKey(issue.Kind));

        Track(found, isPerf: true, since: _perfAt == default ? now : _perfAt, now);

        _previousPerf = kinds;
        _perfAt = now;

        return Publish();
    }

    private void Track(List<StreamIssue> found, bool isPerf, TimeSpan since, TimeSpan now)
    {
        foreach (var issue in found)
        {
            // An issue first seen now has lasted since the previous reading
            if (!_tracked.TryGetValue(issue.Kind, out var tracked))
                _tracked[issue.Kind] = tracked = new Tracked { Since = since, IsPerf = isPerf, Issue = issue };

            var lasted = now - tracked.Since;
            tracked.CleanReadings = 0;
            tracked.SeenAt = now;
            tracked.Issue = issue with
            {
                Value = IsLasting(issue.Kind) ? lasted.TotalSeconds : issue.Value,
                Duration = lasted
            };
        }

        RemoveWhere(tracked => tracked.IsPerf == isPerf && tracked.SeenAt != now &&
                               ++tracked.CleanReadings >= ClearReadings &&
                               (!isPerf || now - tracked.SeenAt >= PerfClearTime));
    }

    private void RemoveWhere(Func<Tracked, bool> isGone)
    {
        foreach (var (kind, _) in _tracked.Where(pair => isGone(pair.Value)).ToList())
            _tracked.Remove(kind);
    }

    private bool Publish()
    {
        var issues = _tracked.Values.Select(tracked => tracked.Issue).OrderBy(issue => issue.Kind).ToList();
        var isChanged = !issues.SequenceEqual(Issues);
        Issues = issues;

        return isChanged;
    }

    private static List<StreamIssue> DetectPerf(StreamPerf? stream, NetworkPerf? network)
    {
        var found = new List<StreamIssue>();

        if (stream == null)
            return found;

        void Check(StreamIssueKind kind, Threshold threshold, double? value)
        {
            if (threshold.Of(value) is { } severity)
                found.Add(new StreamIssue(kind, severity, value!.Value));
        }

        // A server far away always has some, which is nothing to warn of
        if (network?.RoundTripMs is { } roundTrip && roundTrip >= StreamThresholds.RoundTripMs.Critical)
            found.Add(new StreamIssue(StreamIssueKind.HighRoundTrip, StreamIssueSeverity.Warning, roundTrip));

        if (stream.Decoder is { IsBehind: true } decoder)
            found.Add(new StreamIssue(StreamIssueKind.DecoderBehind, StreamIssueSeverity.Critical,
                decoder.OutputPerSecond, decoder.InputPerSecond));

        if (stream.Audio is { } audio && audio.Packets >= MinAudioPackets)
            Check(StreamIssueKind.AudioConcealed, StreamThresholds.ConcealedPercent, audio.ConcealedPercent);

        if (stream.Send is { } send)
        {
            Check(StreamIssueKind.PacketLoss, StreamThresholds.LossPercent, send.LossPercent);

            // A keyframe alone takes the pacer some time
            if (send.PacerMs >= StreamThresholds.PacerMs.Critical)
                found.Add(new StreamIssue(StreamIssueKind.SendDelayed, StreamIssueSeverity.Warning, send.PacerMs));

            if (send.QualityLimitation == "bandwidth")
                found.Add(new StreamIssue(StreamIssueKind.BandwidthLimited, StreamIssueSeverity.Warning, send.BitrateKbps));
        }

        if (stream.Encoder is { } encoder && encoder.InputPerSecond >= MinEncodedPerSecond)
        {
            var left = 1 - encoder.OutputPerSecond / encoder.InputPerSecond;

            if (left > 1 - StreamThresholds.EncoderOutputShare)
                found.Add(new StreamIssue(StreamIssueKind.EncoderBehind, StreamIssueSeverity.Critical, left * 100));
            else if (StreamThresholds.MissedShare.Of(encoder.MissedShare) is { } severity)
                found.Add(new StreamIssue(StreamIssueKind.EncoderBehind, severity, encoder.MissedShare * 100));
        }

        return found;
    }

    private List<StreamIssue> Detect(TransportStatsSample sample, FrameStats? frames, bool isAudioExpected, TimeSpan now)
    {
        var found = new List<StreamIssue>();
        var isStarted = now - _startedAt >= StartGrace;
        var video = Find(sample, MediaType.Video);
        var videoPackets = video?.Packets ?? 0;

        if (video is { } stream)
        {
            if (StreamThresholds.LossPercent.Of(stream.LossPercent) is { } loss)
                found.Add(new StreamIssue(StreamIssueKind.PacketLoss, loss, stream.LossPercent));

            if (StreamThresholds.JitterMs.Of(stream.JitterMs) is { } jitter)
                found.Add(new StreamIssue(StreamIssueKind.HighJitter, jitter, stream.JitterMs));
        }

        // A still screen keeps sending its last frame a few times a second, so silence is the streamer's
        if (isStarted && videoPackets == 0)
            found.Add(new StreamIssue(StreamIssueKind.NoSourceFrames, StreamIssueSeverity.Critical));

        if (frames is { } current && _previousFrames is { } last)
        {
            var received = current.Received - last.Received;
            var dropped = current.Dropped - last.Dropped;
            var seconds = (now - _previousAt).TotalSeconds;

            if (isStarted && videoPackets > 0 && received == 0)
            {
                // A keyframe asked for in an earlier reading may still be on its way
                var isWaiting = video!.Value.KeyframeRequests > 0 || _tracked.ContainsKey(StreamIssueKind.WaitingForKeyframe);
                found.Add(new StreamIssue(isWaiting ? StreamIssueKind.WaitingForKeyframe : StreamIssueKind.DecoderStalled,
                    StreamIssueSeverity.Critical));
            }
            else if (received >= MinFramesForDrops && seconds > 0)
            {
                var share = (double)dropped / received;

                if (StreamThresholds.DroppedShare.Of(share) is { } severity)
                {
                    var frameMs = seconds * 1000 / received;

                    found.Add(current.LateMs >= Math.Max(BurstyLateMs, BurstyLateFrames * frameMs)
                        ? new StreamIssue(StreamIssueKind.BurstyArrival, severity, current.LateMs)
                        : new StreamIssue(StreamIssueKind.RendererBehind, severity, dropped / seconds,
                            received / seconds));
                }
            }
        }

        if (isStarted && isAudioExpected && (Find(sample, MediaType.Audio)?.Packets ?? 0) == 0)
            found.Add(new StreamIssue(StreamIssueKind.NoAudio, StreamIssueSeverity.Warning));

        return found;
    }

    private InboundStreamSample? Find(TransportStatsSample sample, MediaType mediaType)
    {
        foreach (var stream in sample.Inbound ?? [])
        {
            if (stream.UserId == _userId && stream.SourceType == _sourceType && stream.MediaType == mediaType)
                return stream;
        }

        return null;
    }

    // Issues whose figure is how long they last
    private static bool IsLasting(StreamIssueKind kind) => kind is StreamIssueKind.WaitingForKeyframe
        or StreamIssueKind.NoSourceFrames or StreamIssueKind.NoAudio or StreamIssueKind.DecoderStalled;

    private sealed class Tracked
    {
        public TimeSpan Since { get; init; }
        public required StreamIssue Issue { get; set; }
        public int CleanReadings { get; set; }
        public TimeSpan SeenAt { get; set; }

        /// <summary>Found by <see cref="UpdatePerf"/>, which alone can tell that it is over.</summary>
        public bool IsPerf { get; init; }
    }
}
