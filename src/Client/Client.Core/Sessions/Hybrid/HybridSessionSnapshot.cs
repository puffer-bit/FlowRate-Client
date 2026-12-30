namespace Client.Core.Sessions.Hybrid;

/// <summary>A hybrid session as the server had it at one moment, given to a client that returned to its place there.</summary>
/// <param name="Peers">Everyone in the session, ourselves included, by user.</param>
/// <param name="Inbounds">The tracks the SFU has for us.</param>
/// <param name="Outbounds">Our own tracks the SFU takes.</param>
public sealed record HybridSessionSnapshot(IReadOnlyDictionary<int, PeerModel> Peers,
    IReadOnlyList<InboundTrack> Inbounds, IReadOnlyList<OutboundTrack> Outbounds);
