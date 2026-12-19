using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.WebRTC.Sdp;
using Shared.Models.Media;

namespace Client.LibWebRTC.Transport;

/// <summary>
/// The screens and cameras a peer decodes itself, as the browser does in a worker: the peer is told what each
/// video section carries, and its pictures, how it decodes them and what its decoders did come back by mid.
/// </summary>
public sealed partial class LibWebRTCTransport
{
    // The pictures the peer draws itself, by inbound track; touched under _lock
    private readonly Dictionary<string, IVideoSurface> _surfaces = [];

    // The tracks whose pictures went with their release, told outside the lock; touched under _lock
    private readonly List<(int UserId, MediaSourceType SourceType)> _surfacesGone = [];

    public event Action<int, MediaSourceType, IVideoSurface?>? VideoSurfaceChanged;

    /// <summary>
    /// Tells the peer what every video section carries now. Told every time, as the volumes: one told before its
    /// receiver was there would miss it, and the peer keeps what did not change.
    /// </summary>
    private void ApplyPeerVideo()
    {
        if (!_isVideoDecodedByPeer)
            return;

        List<(string Mid, PeerVideoReceive? Receive)> receives = [];
        IMediaPeer? peer;

        lock (_lock)
        {
            peer = _isDisposed ? null : _peer;

            foreach (var slot in _slots.Where(slot => !slot.IsSend && !slot.IsPlaceholder && slot.Kind == VideoKind))
                receives.Add((slot.Mid, ToReceive(slot)));
        }

        if (peer == null)
            return;

        foreach (var (mid, receive) in receives)
            peer.ReceiveVideo(mid, receive);
    }

    // Only inside the lock
    private PeerVideoReceive? ToReceive(Slot slot)
    {
        if (slot.InboundId is not { } inboundId || !_inbounds.TryGetValue(inboundId, out var inbound) ||
            inbound.MediaType != MediaType.Video || RtpCodec.VideoCodecOf(inbound.MimeType) is not { } codec)
            return null;

        var pause = _isVideoDecoding
            ? _videoPauses.GetValueOrDefault((inbound.UserId, inbound.SourceType))
            : VideoPause.Decode;

        return new PeerVideoReceive(inbound.Id, codec, inbound.SourceType, inbound.Profile, pause);
    }

    private void OnVideoSurface(string mid, string inboundId, IVideoSurface? surface)
    {
        InboundTrack? inbound;

        lock (_lock)
        {
            inbound = _isDisposed ? null : FindPeerVideoInboundLocked(mid, inboundId);

            if (inbound == null)
                return;

            if (surface == null)
                _surfaces.Remove(inboundId);
            else
                _surfaces[inboundId] = surface;
        }

        VideoSurfaceChanged?.Invoke(inbound.UserId, inbound.SourceType, surface);
    }

    private void OnPeerVideoDecoding(string mid, string inboundId, VideoDecoding decoding)
    {
        // A report still on its way from a track that was released is dropped
        InboundTrack? inbound;

        lock (_lock)
            inbound = FindPeerVideoInboundLocked(mid, inboundId);

        if (inbound != null)
            VideoDecodingChanged?.Invoke(inbound.UserId, inbound.SourceType, decoding);
    }

    /// <summary>
    /// The video track of <paramref name="mid"/>, while the section still carries <paramref name="inboundId"/>. Only
    /// inside the lock.
    /// </summary>
    private InboundTrack? FindPeerVideoInboundLocked(string mid, string inboundId) =>
        _slots.Any(slot => slot.Mid == mid && slot.InboundId == inboundId) &&
        _inbounds.TryGetValue(inboundId, out var inbound) && inbound.MediaType == MediaType.Video
            ? inbound
            : null;

    // Only inside the lock, from ReleaseLocked
    private void ReleaseSurfaceLocked(string inboundId)
    {
        if (_surfaces.Remove(inboundId) && _inbounds.TryGetValue(inboundId, out var inbound))
            _surfacesGone.Add((inbound.UserId, inbound.SourceType));
    }

    /// <summary>Tells the pictures that went with released tracks; outside the lock.</summary>
    private void RaiseSurfacesGone()
    {
        List<(int UserId, MediaSourceType SourceType)> gone;

        lock (_lock)
        {
            if (_surfacesGone.Count == 0)
                return;

            gone = [.. _surfacesGone];
            _surfacesGone.Clear();
        }

        foreach (var (userId, sourceType) in gone)
            VideoSurfaceChanged?.Invoke(userId, sourceType, null);
    }

    /// <summary>
    /// What the decoders of the peer did, by the SSRCs of the tracks their sections carry, as the streams the
    /// transport decodes report it.
    /// </summary>
    private Dictionary<uint, (DecoderPerf?, VideoReceiveTiming?)> PeerDecoders(IReadOnlyDictionary<string, DecoderPerf>? decoders)
    {
        Dictionary<uint, (DecoderPerf?, VideoReceiveTiming?)> result = [];

        if (decoders == null)
            return result;

        lock (_lock)
        {
            foreach (var (mid, perf) in decoders)
            {
                if (_slots.FirstOrDefault(slot => slot.Mid == mid) is { InboundId: { } inboundId } &&
                    _inbounds.TryGetValue(inboundId, out var inbound) && inbound.MediaType == MediaType.Video)
                    result[inbound.SSRC] = (perf, null);
            }
        }

        return result;
    }
}
