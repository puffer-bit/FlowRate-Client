using Client.Core.Sessions.Hybrid;

namespace Client.Application.Sessions.Hybrid;

/// <summary>Who is in the session after the connection to the server was lost and came back.</summary>
/// <param name="Peers">Everyone, ourselves included, by user.</param>
/// <param name="IsResumed">We returned to our place, on the same transport; false after an ordinary rejoin.</param>
public sealed record HybridSessionPeersRestored(IReadOnlyDictionary<int, PeerModel> Peers, bool IsResumed);
