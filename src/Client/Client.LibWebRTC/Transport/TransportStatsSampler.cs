using Client.Core.Sessions.Hybrid;
using Shared.Models.Media;

namespace Client.LibWebRTC.Transport;

/// <summary>
/// Turns the counters of every few readings of the statistics into what happened since the
/// previous sample.
/// </summary>
/// <remarks>Not thread-safe: the caller runs every call under one lock.</remarks>
internal sealed class TransportStatsSampler
{
    // The transport passes a reading with the counters every second (see LibWebRTCTransport.CountersInterval),
    // while the ones for the speaking indicator come far more often: a sample every 2 s
    public const int ReadingsPerSample = 2;

    /// <summary>
    /// How many samples the losses are told from: 6 s of them.
    /// </summary>
    public const int SamplesPerWindow = 3;

    // ICE checks a stable pair every 2.5 s, so every sample or two sees a new answer
    private const int MaxSamplesWithoutResponse = 3;

    private readonly Dictionary<uint, InboundCounters> _previousInbound = [];
    private readonly Dictionary<uint, long> _previousOutbound = [];
    private readonly Queue<List<(uint Ssrc, int UserId, long Received, long Lost)>> _inboundWindow = new();
    private readonly Queue<List<(uint Ssrc, long Sent, double FractionLost)>> _outboundWindow = new();
    private long? _checkResponses;
    private int _samplesWithoutResponse;
    private int _readings;

    /// <param name="findInbound">The inbound track with the given SSRC.</param>
    /// <param name="findOutbound">The track we send with the given SSRC.</param>
    /// <returns>The sample, or null on a reading between two samples.</returns>
    public TransportStatsSample? Read(StreamCounters counters, Func<uint, InboundTrack?> findInbound,
        Func<uint, OutboundTrack?> findOutbound)
    {
        if (_readings++ % ReadingsPerSample != 0)
            return null;

        long received = 0;
        long lost = 0;
        var streams = new List<InboundStreamSample>();
        var arrived = new List<(uint Ssrc, int UserId, long Received, long Lost)>();

        foreach (var current in counters.Inbound.Where(stream => stream.Packets > 0))
        {
            if (!_previousInbound.TryGetValue(current.Ssrc, out var last))
                continue;

            var packets = Math.Max(0, current.Packets - last.Packets);
            var missing = Math.Max(0, current.Lost - last.Lost);
            received += packets;
            lost += missing;

            if (findInbound(current.Ssrc) is { } track)
            {
                // The lost count goes back when a late packet comes, so it is only cut off over the window
                arrived.Add((current.Ssrc, track.UserId, packets, current.Lost - last.Lost));
                streams.Add(new InboundStreamSample(track.UserId, track.SourceType, track.MediaType, packets,
                    packets + missing > 0 ? 100.0 * missing / (packets + missing) : 0, current.JitterMs,
                    (uint)Math.Max(0, current.KeyframeRequests - last.KeyframeRequests)));
            }
        }

        // Only the streams that still carry packets: the statistics repeat the last report of a stopped one,
        // and of every stream once ICE has lost its pair
        var reports = counters.Outbound
            .Where(stream => counters.IsOverTcp != null && findOutbound(stream.Ssrc) != null &&
                             stream.Packets > _previousOutbound.GetValueOrDefault(stream.Ssrc, long.MaxValue))
            .ToList();

        // A voice tells nothing of our own loss, see TransportStatsSample.OutboundLossPercent
        var reported = reports
            .Where(stream => stream.FractionLost != null && findOutbound(stream.Ssrc)?.MediaType != MediaType.Audio)
            .Select(stream => (stream.Ssrc, stream.Packets - _previousOutbound[stream.Ssrc], stream.FractionLost!.Value))
            .ToList();

        Push(_inboundWindow, arrived);
        Push(_outboundWindow, reported);

        _previousInbound.Clear();
        _previousOutbound.Clear();

        foreach (var stream in counters.Inbound)
            _previousInbound[stream.Ssrc] = stream;

        foreach (var stream in counters.Outbound)
            _previousOutbound[stream.Ssrc] = stream.Packets;

        return new TransportStatsSample(RoundTrip(counters, reports),
            received + lost > 0 ? 100.0 * lost / (received + lost) : 0, OutboundLoss(), streams, counters.IsOverTcp,
            InboundWindow());
    }

    /// <summary>
    /// The round trip of the checks of ICE while the SFU answers them, and of its receiver reports only where
    /// the peer reports no checks: the statistics repeat the last report as well as the last check.
    /// </summary>
    private double? RoundTrip(StreamCounters counters, List<OutboundCounters> reports)
    {
        if (counters.CheckRoundTripMs is { } check)
        {
            // Another number, not a greater one: a new pair counts from the start
            _samplesWithoutResponse = counters.CheckResponses == null || counters.CheckResponses != _checkResponses
                ? 0
                : _samplesWithoutResponse + 1;
            _checkResponses = counters.CheckResponses;

            return _samplesWithoutResponse < MaxSamplesWithoutResponse ? check : null;
        }

        var roundTrips = reports.Select(stream => stream.RoundTripMs).OfType<double>().Where(ms => ms > 0).ToList();
        return roundTrips.Count > 0 ? roundTrips.Average() : null;
    }

    private List<InboundPackets> InboundWindow() => _inboundWindow
        .SelectMany(sample => sample)
        .GroupBy(stream => (stream.Ssrc, stream.UserId))
        .Select(stream => new InboundPackets(stream.Key.UserId, stream.Sum(part => part.Received),
            Math.Max(0, stream.Sum(part => part.Lost))))
        .ToList();

    // The worst of the streams, each by the reports of the window weighed by the packets sent
    private double? OutboundLoss() => _outboundWindow
        .SelectMany(sample => sample)
        .GroupBy(stream => stream.Ssrc)
        .Select(stream => (Sent: stream.Sum(part => part.Sent), Lost: stream.Sum(part => part.Sent * part.FractionLost)))
        .Where(stream => stream.Sent >= TransportStatsSample.MinPacketsForLoss)
        .Select(stream => (double?)(100 * stream.Lost / stream.Sent))
        .Max();

    private static void Push<T>(Queue<T> window, T sample)
    {
        window.Enqueue(sample);

        if (window.Count > SamplesPerWindow)
            window.Dequeue();
    }
}
