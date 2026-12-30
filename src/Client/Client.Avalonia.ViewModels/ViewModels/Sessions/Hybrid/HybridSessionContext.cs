using Client.Core.Sessions.Hybrid;
using ReactiveUI;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// State of the session that every part of <see cref="ActiveHybridSessionVM"/> reads.
/// Each property has a single writer, noted on it, so the parts don't step on each other.
/// </summary>
public sealed class HybridSessionContext : ReactiveObject
{
    /// <summary>The session as the server describes it. Replaced by <see cref="HybridLifecycleVM"/> when the server reconfigures it.</summary>
    public HybridSessionModel Model
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public int CurrentUserId { get; }

    /// <summary>Which server we're on, for the mutes and the away state remembered per server.</summary>
    public string CoordinatorInstanceId { get; }

    /// <summary>The session is closed and disposed. Set by <see cref="ActiveHybridSessionVM.Dispose"/>.</summary>
    public bool IsClosed { get; set; }

    /// <summary>The WebRTC transport is up, so tracks can be sent. Written by <see cref="HybridLifecycleVM"/>.</summary>
    public bool IsTransportConnected
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The server is lost while the voice goes on: we can mute, hide and stop, but nothing new starts.
    /// Written by <see cref="HybridLifecycleVM"/>.
    /// </summary>
    public bool IsServerAway
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The server let us in: the session needs no approval, we host it, or the host approved us.
    /// Nothing is sent or received until then. Written by <see cref="HybridPeersVM"/>.
    /// </summary>
    public bool IsAdmitted
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Our roles let us speak in this session. Written by <see cref="HybridPeersVM"/>.</summary>
    public bool CanSpeak
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Our roles let us share the screen and the camera in this session. Written by <see cref="HybridPeersVM"/>.</summary>
    public bool CanShareVideo
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public HybridSessionContext(HybridSessionModel model, int currentUserId, string coordinatorInstanceId)
    {
        Model = model;
        CurrentUserId = currentUserId;
        CoordinatorInstanceId = coordinatorInstanceId;
    }
}
