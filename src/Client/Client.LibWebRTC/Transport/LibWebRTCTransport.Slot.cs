using Client.WebRTC.Sdp;

namespace Client.LibWebRTC.Transport;

public sealed partial class LibWebRTCTransport
{
    private const string AudioKind = "audio";
    private const string VideoKind = "video";

    /// <summary>
    /// One m-section. A sending one is only reused for sending, a receiving one for receiving, and
    /// each only for its kind.
    /// </summary>
    private sealed class Slot
    {
        public bool IsSend { get; init; }

        /// <summary>
        /// The mid of the section: the index of its m-line where the SFU offered it, the one of our own
        /// offer for a section we added. Changes only while the peer has yet to hear of the section, when our offer
        /// gave its mid to a section of its own.
        /// </summary>
        public required string Mid { get; set; }

        /// <summary>The kind of the m-line, audio or video.</summary>
        public string Kind { get; init; } = AudioKind;

        /// <summary>The section of m-line 0 that only brings the transport up.</summary>
        public bool IsPlaceholder { get; init; }

        public string? InboundId { get; set; }

        public string? OutboundId { get; set; }

        /// <summary>
        /// The codec of the track the section carried last; an emptied section keeps offering it. For a
        /// section we send in, the one our offer and the answer of the SFU agreed on, in our payload type.
        /// </summary>
        public RtpCodec? LastCodec { get; set; }

        /// <summary>
        /// The header extensions a section we send in was answered with, in the ids of our offer: every
        /// later description of the SFU keeps them.
        /// </summary>
        public IReadOnlyList<SdpHeaderExtension> HeaderExtensions { get; set; } = [];

        /// <summary>
        /// The section sent a screen until it stopped, which the SFU only pauses. The section goes on
        /// sending, nothing: emptied, libwebrtc would end the stream with an RTCP BYE and start another
        /// one when the screen is back. Kept, the stream goes on with the next sequence number, as the
        /// SFU wants of a paused producer: it drops the packets after a jump, and those are the keyframe
        /// every viewer waits for. Only a screen takes such a section again, in the same stream, so the
        /// SFU resumes the producer.
        /// </summary>
        public bool IsPaused { get; set; }

        // A native answer reuses its previously negotiated feedback for a codec. An offer of the SFU can
        // therefore enable NACK while the answer and receive stream keep it disabled. Reuse receiving
        // sections only with the same NACK setting; other sections stay inactive.
        public bool Carries(string mimeType, bool? nackEnabled = null) =>
            LastCodec == null ||
            ((string.IsNullOrEmpty(mimeType) ||
              LastCodec.EncodingName.Equals(RtpCodec.EncodingNameOf(mimeType), StringComparison.OrdinalIgnoreCase)) &&
             (nackEnabled == null || LastCodec.IsNackEnabled == nackEnabled));
    }
}
