namespace Client.Core.Sessions.Hybrid;

/// <summary>
/// How many packets of one stream of a user came and how many were lost.
/// </summary>
public readonly record struct InboundPackets(int UserId, long Received, long Lost);
