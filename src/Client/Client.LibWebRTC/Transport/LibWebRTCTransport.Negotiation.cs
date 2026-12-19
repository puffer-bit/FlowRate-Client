using System.Globalization;
using Client.WebRTC.Sdp;

namespace Client.LibWebRTC.Transport;

public sealed partial class LibWebRTCTransport
{
    /// <summary>
    /// Runs a round the SFU offers, over the current sections. A round asked for while another one runs
    /// is coalesced into a single follow-up, which waits for the rounds we offer.
    /// </summary>
    private bool Negotiate()
    {
        IMediaPeer peer;
        string offer;
        List<SendSection> sends;

        lock (_lock)
        {
            if (_isDisposed || _peer == null || _transportParameters == null)
                return false;

            if (_isNegotiating)
            {
                _isNegotiationPending = true;
                return true;
            }

            _isNegotiating = true;
            peer = _peer;

            var sections = BuildSections(_slots);
            sends = BuildSends();
            _roundSections = sections;
            offer = SdpBuilder.Build(_transportParameters, sections);
        }

        LogRemoteDescription(_sessionId, offer);

        try
        {
            peer.Negotiate(offer, sends);
            return true;
        }
        catch (Exception exception)
        {
            LogNegotiationFailed(_sessionId, exception.Message);
            CompleteNegotiation();
            return false;
        }
    }

    /// <summary>
    /// What goes into the sections we send in: the source of each running track, nothing in the
    /// section of a paused screen. Only inside the lock.
    /// </summary>
    private List<SendSection> BuildSends() => _slots
        .Where(slot => slot.IsSend)
        .Select(slot => slot.OutboundId != null && _outbounds.TryGetValue(slot.OutboundId, out var outbound)
            ? new SendSection(slot.Mid, slot.Kind, _outgoingVideos.GetValueOrDefault(outbound.Id)?.Source,
                _outgoingSounds.GetValueOrDefault(outbound.Id)?.Source)
            : slot.IsPaused ? new SendSection(slot.Mid, slot.Kind) : null)
        .OfType<SendSection>()
        .ToList();

    /// <summary>
    /// Turns the slots into sections of the description of the SFU, an offer or an answer. An empty set
    /// still produces one, because a description without media carries no transport to bring up. Only
    /// inside the lock.
    /// </summary>
    private List<SdpMediaSection> BuildSections(IReadOnlyList<Slot> slots)
    {
        if (_slots.Count == 0)
        {
            _slots.Add(new Slot { Mid = NextMid(), IsPlaceholder = true });
            slots = _slots;
        }

        return slots.Select(slot =>
        {
            if (slot.IsPlaceholder)
                return new SdpMediaSection { Mid = slot.Mid, Kind = AudioKind, Direction = SdpDirection.SendOnly, Codec = RtpCodec.Opus() };

            if (slot.IsSend && slot.LastCodec != null &&
                ((slot.OutboundId != null && _outbounds.ContainsKey(slot.OutboundId)) || slot.IsPaused))
                return new SdpMediaSection
                {
                    Mid = slot.Mid, Kind = slot.Kind, Direction = SdpDirection.RecvOnly, Codec = slot.LastCodec,
                    HeaderExtensions = slot.HeaderExtensions
                };

            if (!slot.IsSend && slot.InboundId != null && _inbounds.TryGetValue(slot.InboundId, out var inbound))
            {
                slot.LastCodec = RtpCodec.FromInbound(inbound);
                return new SdpMediaSection
                {
                    Mid = slot.Mid,
                    Kind = slot.Kind,
                    Direction = SdpDirection.SendOnly,
                    Codec = slot.LastCodec,
                    SSRC = inbound.SSRC,
                    InboundId = inbound.Id
                };
            }

            // An m-line keeps its kind for good, so an emptied section of a picture stays a video one
            return new SdpMediaSection
            {
                Mid = slot.Mid,
                Kind = slot.Kind,
                Direction = SdpDirection.Inactive,
                Codec = slot.LastCodec ?? (slot.Kind == VideoKind ? RtpCodec.H264() : RtpCodec.Opus())
            };
        }).ToList();
    }

    /// <summary>
    /// A mid for a section the SFU offers: its index, unless our engine gave that to a section of its own.
    /// Only inside the lock.
    /// </summary>
    private string NextMid()
    {
        for (var index = _slots.Count; ; index++)
        {
            var mid = index.ToString(CultureInfo.InvariantCulture);
            if (_slots.All(slot => slot.Mid != mid))
                return mid;
        }
    }

    private void OnNegotiated(string localSdp)
    {
        LogLocalDescription(_sessionId, localSdp);

        bool isFirst;
        List<string> ready;

        lock (_lock)
        {
            isFirst = !_isDtlsPublished;
            _isDtlsPublished = true;

            ready = _roundSections
                .Select(section => section.InboundId)
                .OfType<string>()
                .Where(inboundId => _inbounds.ContainsKey(inboundId) && _readyInbounds.Add(inboundId))
                .ToList();
        }

        // The certificate does not change between rounds, so the SFU is told about it once
        if (isFirst)
        {
            if (LocalDtlsParameters.Parse(localSdp) is { } dtls)
                LocalDtlsParametersReady?.Invoke(dtls);
            else
                LogLocalFingerprintMissing(_sessionId);
        }

        // The SFU starts the tracks only once it hears of them, so nothing may come in the way of this
        if (ready.Count > 0)
            InboundsReady?.Invoke(ready);

        try
        {
            // The receivers of the new sections exist only now
            ApplyVolumes();
            ApplyJitterBuffers();
            ApplyPeerVideo();
        }
        finally
        {
            CompleteNegotiation();
        }
    }

    private void OnNegotiationFailed(string error)
    {
        LogNegotiationFailed(_sessionId, error);

        OfferRound? round;

        lock (_lock)
            round = _offerRound is { IsOffered: false } waiting ? waiting : null;

        // The offer itself failed: the round that waits for it gives up, and ends the round
        if (round != null)
        {
            round.Offered.TrySetResult(null);
            return;
        }

        CompleteNegotiation();
    }

    /// <summary>
    /// Ends a round: hands the turn to a round we offer that waits for it, or runs the round of the SFU
    /// asked for meanwhile.
    /// </summary>
    private void CompleteNegotiation()
    {
        bool isPending;
        TaskCompletionSource<bool>? turn = null;

        lock (_lock)
        {
            _offerRound = null;

            if (_offerTurns.Count > 0 && !_isDisposed && _peer != null)
            {
                // The round we offer takes over the turn, still negotiating
                turn = _offerTurns.Dequeue();
                isPending = false;
            }
            else
            {
                _isNegotiating = false;
                isPending = _isNegotiationPending;
                _isNegotiationPending = false;
            }
        }

        if (turn != null)
            turn.TrySetResult(true);
        else if (isPending)
            Task.Run(Negotiate);
    }

    /// <summary>
    /// Waits until no round runs and takes the turn for a round we offer. False when the transport closed.
    /// </summary>
    private Task<bool> TakeOfferTurnAsync()
    {
        lock (_lock)
        {
            if (_isDisposed || _peer == null)
                return Task.FromResult(false);

            if (!_isNegotiating)
            {
                _isNegotiating = true;
                return Task.FromResult(true);
            }

            var turn = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _offerTurns.Enqueue(turn);
            return turn.Task;
        }
    }

    private void OnOffered(string localSdp)
    {
        LogLocalOffer(_sessionId, localSdp);

        OfferRound? round;

        lock (_lock)
        {
            round = _offerRound;

            if (round != null)
                round.IsOffered = true;
        }

        round?.Offered.TrySetResult(localSdp);
    }

    /// <summary>A round we offer, while it waits for the offer of the peer.</summary>
    private sealed class OfferRound
    {
        public TaskCompletionSource<string?> Offered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The offer is applied; a failure after it belongs to the answer.</summary>
        public bool IsOffered { get; set; }
    }

    /// <summary>
    /// The answer of the SFU to our offer: the sections as the SFU describes them, each with a codec our offer
    /// has under the payload type it has it under. Only inside the lock.
    /// </summary>
    private string BuildAnswer(LocalOffer offer, IReadOnlyList<Slot> slots)
    {
        var sections = BuildSections(slots).Select(section =>
        {
            if (offer.Find(section.Mid) is not { } offered || offered.Codecs.Count == 0)
                return section;

            var codec = section.Codec;
            var match = offered.Codecs.FirstOrDefault(item => item.PayloadType == codec.PayloadType &&
                                                              RtpCodec.EncodingNameOf(item.MimeType).Equals(codec.EncodingName,
                                                                  StringComparison.OrdinalIgnoreCase));

            if (match != null)
                return section;

            // Our engine changed the payload types of a section it negotiated before; the stream of the SFU
            // goes on in its own, so the section is only kept valid
            LogAnswerCodecMissing(_sessionId, section.Mid, codec.EncodingName, codec.PayloadType);
            var first = offered.Codecs[0];
            return section with
            {
                Direction = section.Direction == SdpDirection.SendOnly ? section.Direction : SdpDirection.Inactive,
                Codec = new RtpCodec
                {
                    PayloadType = first.PayloadType,
                    EncodingName = RtpCodec.EncodingNameOf(first.MimeType),
                    ClockRate = first.ClockRate,
                    Channels = first.Channels > 0 ? first.Channels : null,
                    FormatParameters = string.IsNullOrEmpty(first.FormatParameters) ? null : first.FormatParameters
                },
                HeaderExtensions = []
            };
        }).ToList();

        _roundSections = sections;

        // We offered actpass; the SFU takes the server side, so we stay the DTLS client of the first round
        return SdpBuilder.Build(_transportParameters!, sections, "passive");
    }
}
