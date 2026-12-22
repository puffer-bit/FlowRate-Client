namespace Client.Core.Sessions.Hybrid;

/// <summary>
/// How the media of a session fared between two readings of the transport statistics.
/// </summary>
/// <param name="RoundTripMs">
/// The round trip to the SFU by the connectivity checks of ICE, which go on without any media, or by the
/// receiver reports of the SFU where the peer does not report the checks. Null while neither is known, and
/// once the SFU stops answering the checks.
/// </param>
/// <param name="InboundLossPercent">
/// The share of the packets sent to us since the previous reading that never came, lost on the way of their
/// senders as well as on ours; see <see cref="OwnInboundLossPercent"/>.
/// </param>
/// <param name="OutboundLossPercent">
/// The share of the packets of the videos we send that the SFU reports lost over the window of the losses, or
/// null while we send fewer than <see cref="MinPacketsForLoss"/>. Not of a voice: Opus is
/// sent with in-band FEC, and for such a stream mediasoup reports the worst loss of the ones who hear
/// it instead of its own, so the sender adds more FEC. A listener on a bad network showed our loss high.
/// </param>
/// <param name="Inbound">
/// Every stream we receive that carried packets before; a stream that never carried any is not in it.
/// </param>
/// <param name="IsOverTcp">The media goes over a TCP candidate pair, where a lost packet holds back the ones after it, or null while ICE has not picked a pair.</param>
/// <param name="Window">
/// The packets of every stream we received over the last seconds, longer than between two readings: the losses
/// of the users are told from them.
/// </param>
public readonly record struct TransportStatsSample(double? RoundTripMs, double InboundLossPercent,
    double? OutboundLossPercent, IReadOnlyList<InboundStreamSample>? Inbound = null, bool? IsOverTcp = null,
    IReadOnlyList<InboundPackets>? Window = null)
{
    private const double GoodRoundTripMs = 150;
    private const double FairRoundTripMs = 300;
    private const double GoodLossPercent = 2;
    private const double FairLossPercent = 8;

    /// <summary>
    /// With fewer packets in the window one lost packet reads as a bad network: a silent voice with DTX sends
    /// only a few packets a second.
    /// </summary>
    public const long MinPacketsForLoss = 100;

    /// <summary>
    /// The share of the packets sent to us lost on our own side of the SFU, as far as it can be told, or null
    /// while nobody sends enough of them.
    /// </summary>
    /// <remarks>
    /// A stream we receive loses packets on the way of its sender to the SFU as well as on ours, and
    /// the SFU forwards them lost. What every sender loses alike is ours, so it is the smallest loss of
    /// the senders; a single sender cannot be told apart from us, and all of its loss counts.
    /// </remarks>
    public double? OwnInboundLossPercent
    {
        get
        {
            var senders = LossByUser().Values.Where(user => user.Packets >= MinPacketsForLoss).ToList();
            return senders.Count > 0 ? senders.Min(user => user.LossPercent) : null;
        }
    }

    /// <summary>
    /// The worse of the losses known, or null while neither is.
    /// </summary>
    public double? LossPercent => (OwnInboundLossPercent, OutboundLossPercent) switch
    {
        ({ } inbound, { } outbound) => Math.Max(inbound, outbound),
        var (inbound, outbound) => inbound ?? outbound
    };

    /// <summary>
    /// The loss of each user's streams together, by the packets of each, and how many packets
    /// were sent to us, over the window.
    /// </summary>
    public Dictionary<int, (long Packets, double LossPercent)> LossByUser()
    {
        var totals = new Dictionary<int, (long Received, long Lost)>();

        foreach (var stream in Window ?? [])
        {
            var total = totals.GetValueOrDefault(stream.UserId);
            totals[stream.UserId] = (total.Received + stream.Received, total.Lost + stream.Lost);
        }

        return totals.ToDictionary(pair => pair.Key, pair =>
        {
            var (received, lost) = pair.Value;
            return (received + lost, received + lost > 0 ? 100.0 * lost / (received + lost) : 0);
        });
    }

    /// <summary>
    /// The share of the packets of a user lost on the way of that user to the SFU: what is lost of
    /// their streams beyond <see cref="OwnInboundLossPercent"/>. All of it while they are the only
    /// sender, see there. Null while they send too little to tell.
    /// </summary>
    public double? SenderLossPercent(int userId)
    {
        return SenderLossByUser().TryGetValue(userId, out var loss) ? loss : null;
    }

    /// <summary>
    /// The sender-side loss of all users who send enough to tell, computed together for a reading of the peer
    /// list.
    /// </summary>
    public Dictionary<int, double> SenderLossByUser()
    {
        var users = LossByUser();
        var senders = 0;
        var ownLoss = double.PositiveInfinity;
        foreach (var user in users.Values)
        {
            if (user.Packets < MinPacketsForLoss)
                continue;

            senders++;
            ownLoss = Math.Min(ownLoss, user.LossPercent);
        }

        var losses = new Dictionary<int, double>(users.Count);
        foreach (var (userId, user) in users)
        {
            if (user.Packets >= MinPacketsForLoss)
                losses.Add(userId, senders > 1 ? Math.Max(0, user.LossPercent - ownLoss) : user.LossPercent);
        }

        return losses;
    }

    /// <summary>
    /// The worse of what the round trip and the loss say. Either alone is enough for a rating; without both
    /// it is unknown, not good.
    /// </summary>
    public ConnectionQuality Quality
    {
        get
        {
            var knownLoss = LossPercent;

            if (RoundTripMs == null && knownLoss == null)
                return ConnectionQuality.Unknown;

            var roundTrip = RoundTripMs ?? 0;
            var loss = knownLoss ?? 0;

            if (roundTrip < GoodRoundTripMs && loss < GoodLossPercent)
                return ConnectionQuality.Good;

            if (roundTrip < FairRoundTripMs && loss < FairLossPercent)
                return ConnectionQuality.Fair;

            return ConnectionQuality.Poor;
        }
    }
}

public enum ConnectionQuality
{
    Unknown,
    Good,
    Fair,
    Poor
}
