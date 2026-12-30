using Shared.Enums;

namespace Client.Core.Sessions.Hybrid;

public sealed class PeerModel
{
    public required int UserId { get; init; }
    public bool IsConnected { get; init; }
    public bool IsApproved { get; init; }
    public bool IsRejected { get; init; }
    public HybridSessionPeerState State { get; set; }

    /// <summary>
    /// The user lost the server and may come back within a while; the voice may well go on, it does not take the
    /// same way.
    /// </summary>
    public bool IsReconnecting { get; set; }

    /// <summary>
    /// Set while the microphone is muted or voice has not started; the server sends it to everyone.
    /// </summary>
    public bool IsMicrophoneMuted { get; set; }

    /// <summary>
    /// Set when the user turned the sound of the session off and hears nobody; the server sends it
    /// to everyone.
    /// </summary>
    public bool IsSoundMuted { get; set; }

    /// <summary>
    /// Set while the user is away from the keyboard, with the reason they gave; the server sends it to everyone.
    /// </summary>
    public bool IsAfk { get; set; }
    public string? AfkReason { get; set; }

    /// <summary>
    /// Set while the user shows a screen; the server tells everyone, the track goes only to those
    /// who receive it.
    /// </summary>
    public bool IsScreenShareActive { get; set; }

    /// <summary>
    /// Set while the shown screen carries sound as well.
    /// </summary>
    public bool IsScreenAudioActive { get; set; }

    /// <summary>How the shown screen is sent, while there is one; its codec is Undefined from older servers.</summary>
    public Shared.Models.Media.VideoStreamInfo? ScreenShareStream { get; set; }

    /// <summary>
    /// Set while the camera of the user is on; the server tells everyone, the track goes only to the
    /// peers of the session.
    /// </summary>
    public bool IsCameraActive { get; set; }

    /// <summary>How the camera is sent, while it is on; its codec is Undefined from older servers.</summary>
    public Shared.Models.Media.VideoStreamInfo? CameraStream { get; set; }

    /// <summary>The video codecs the device of the user decodes; null when it did not tell.</summary>
    public IReadOnlyList<Shared.Enums.WebRTC.WebRTCVideoCodecs>? DecodedCodecs { get; init; }

    /// <summary>
    /// The device of the user plays pictures, but not in this codec. False when it did not tell, and for one that
    /// plays none at all, such as a browser: no other codec would help it.
    /// </summary>
    public bool CannotDecode(Shared.Enums.WebRTC.WebRTCVideoCodecs codec) =>
        DecodedCodecs is { Count: > 0 } decoded && !decoded.Contains(codec);

    /// <summary>
    /// The server sends the peer media of the session (a voice, a camera, a watched screen share or its sound).
    /// Shown on bots only, as a recording mark: a person receives the voices all the time.
    /// </summary>
    public bool IsListening { get; set; }

    /// <summary>The users whose screen shares this peer watches.</summary>
    public IReadOnlyList<int> WatchedScreenShares { get; init; } = [];

    /// <summary>
    /// A copy for one view model: the same notification reaches several lists, and each changes its own peer,
    /// so a shared instance would make the second list see the change as already applied and skip its update.
    /// </summary>
    public PeerModel Copy() => (PeerModel)MemberwiseClone();
}
