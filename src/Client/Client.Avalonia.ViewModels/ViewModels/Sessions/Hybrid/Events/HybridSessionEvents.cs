using Client.Application.Sessions.Hybrid;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Client.Core.Users;

namespace Client.ViewModels.Sessions.Hybrid.Events;

// Events of one hybrid session, as HybridSessionEventSource publishes them on the UI thread.
// Coordinator events (PeerJoinedEvent, PeerLeftEvent, UserUpdatedEvent and so on) are published as they are;
// the records below wrap everything that comes in as plain delegate arguments.
// Events of other sessions are dropped before they get here, so these carry no session id.

/// <summary>Someone started or stopped sharing their screen. Also raised for our own share.</summary>
public sealed record ScreenShareChangedEvent(int UserId, bool IsSharing);

/// <summary>A screen share is about to stop and come back on a new track, e.g. after the media settings changed.</summary>
public sealed record ScreenShareRestartingEvent(int UserId);

/// <summary>We started or stopped receiving someone's screen.</summary>
public sealed record ScreenWatchChangedEvent(int UserId, bool IsWatched);

/// <summary>Someone turned their camera on or off.</summary>
public sealed record CameraChangedEvent(int UserId, bool IsActive);

/// <summary>The WebRTC transport changed state.</summary>
public sealed record SessionStateChangedEvent(HybridSessionState State);

/// <summary>
/// The server is lost while the media goes on, or it is back; the state is in <see cref="HybridSessionContext.IsServerAway"/>.
/// </summary>
public sealed record ServerAwayChangedEvent(bool IsAway);

/// <summary>The server is back after a loss, with everyone in the session now.</summary>
public sealed record ParticipantsRestoredEvent(HybridSessionPeersRestored Restored);

/// <summary>The media pipeline reported an error, such as a capture that failed.</summary>
public sealed record SessionErrorEvent(HybridSessionError Error);

/// <summary>A new sample of transport stats (bitrate, loss, RTT).</summary>
public sealed record StatsSampledEvent(TransportStatsSample Sample);

/// <summary>A new report on how the encoders and decoders are doing.</summary>
public sealed record PerfSampledEvent(MediaPerfReport Report);

/// <summary>The connection has brought our media in line with what we asked for, e.g. after a reconnect.</summary>
public sealed record MediaAppliedEvent;

/// <summary>Our voice, screen or camera failed to start, either just now or when it was restored after a reconnect.</summary>
public sealed record MediaFailedEvent(HybridMediaKind Kind, RequestResult Result, string? Details);

/// <summary>The system closed the screen capture (e.g. the user stopped it from the portal or the OS).</summary>
public sealed record ScreenCastClosedEvent;

/// <summary>The audio settings changed: microphone, gain, noise suppression and so on.</summary>
public sealed record AudioSettingsChangedEvent(AudioSettings Settings);

/// <summary>Someone started or stopped speaking.</summary>
public sealed record SpeakingChangedEvent(int UserId, bool IsSpeaking);

/// <summary>The volume or mute of a peer's voice or screen sound changed, possibly from another session's UI.</summary>
public sealed record PlaybackChangedEvent(int UserId, PeerAudioChannel Channel, PeerPlayback Playback);

/// <summary>A peer list asked to start or stop watching someone's screen in this session.</summary>
public sealed record ScreenWatchRequestedEvent(int UserId, bool IsWatched);

/// <summary>A peer list asked to start or stop watching someone's camera in this session.</summary>
public sealed record CameraWatchRequestedEvent(int UserId, bool IsWatched);

/// <summary>The server changed the session: name, media settings, host.</summary>
public sealed record HybridSessionReconfiguredEvent(HybridSessionModel Model);

/// <summary>Our roles on the server changed.</summary>
public sealed record PermissionsChangedEvent(CoordinatorPermissions Permissions);

/// <summary>The video settings changed: an encoder, a decoder or H.264 High may have been turned on or off.</summary>
public sealed record VideoSettingsChangedEvent;

/// <summary>The interface language changed.</summary>
public sealed record LanguageChangedEvent;

/// <summary>
/// Any peer event of this session, used to keep track of who watches whose screen.
/// Wrapped so that it doesn't reach the handlers of the specific peer events a second time:
/// a handler of <see cref="HybridSessionPeerEvent"/> would otherwise also get every PeerJoinedEvent, PeerLeftEvent and so on.
/// </summary>
public sealed record AudienceChangedEvent(HybridSessionPeerEvent Event);

// Events the parts of the session publish themselves

/// <summary>
/// We're in: the server let us join and the connection has the list of peers. Published by <see cref="HybridLifecycleVM"/>,
/// after which every part loads its initial state (peers, screens already shared, our voice).
/// </summary>
public sealed record SessionJoinedEvent;

/// <summary>
/// The names and avatars of the peers we found on joining have arrived. Published by <see cref="HybridPeersVM"/>
/// on its own, so that the other parts don't wait for the server while they load the rest.
/// </summary>
public sealed record SessionUsersLoadedEvent;

/// <summary>The server changed the media settings of the session; every track restarts with the new ones.</summary>
public sealed record SessionMediaChangedEvent;

/// <summary>Our own screen share ended on our side: stopped by us, or failed to start.</summary>
/// <param name="Failed">It failed to start, so its tile is taken away right now instead of waiting for the server.</param>
public sealed record OwnScreenShareEndedEvent(bool Failed);
