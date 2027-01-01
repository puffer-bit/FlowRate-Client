using System;
using Client.Application.Chat;
using Client.Application.Coordinator.Users;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Application.Settings;
using Client.Application.Sounds;
using Client.Services;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.ViewModels.Sessions;

/// <summary>
/// The services every opened chat uses.
/// </summary>
public sealed record ChatSessionServices(
    IChatCacheStore Caches,
    IChatMediaUploader MediaUploader,
    IChatImageService Images,
    IDismissedPromptsRepository DismissedPrompts,
    IMediaCache MediaCache,
    IAppearanceService? Appearance = null,
    ChatReceipts? Receipts = null,
    ChatAttachmentOptions? AttachmentOptions = null,
    Client.ViewModels.Sessions.Chat.ChatDrafts? Drafts = null,
    Client.Application.Tasks.ITaskTracker? Tasks = null,
    Client.ViewModels.Sessions.Chat.ChatOutbox? Outbox = null);

/// <summary>
/// The services the hybrid session we are in uses. Resolved only when a session is entered: a
/// platform without voice does not register all of them.
/// </summary>
/// <param name="CreateScreenCastClient">Null where screens cannot be shared through a portal.</param>
/// <param name="ScreenSources">Null where the screens to share cannot be listed.</param>
/// <param name="AudioApps">Null where the sound of an application cannot be shared.</param>
/// <param name="StartsCameraWithoutDialog">
/// The camera starts right away with the last used one and the saved quality instead of asking in the sources
/// dialog. Set on phones, where cameras are switched while sending.
/// </param>
public sealed record HybridSessionServices(
    Func<IScreenCastClient>? CreateScreenCastClient,
    IAudioPlayerService AudioPlayer,
    IAudioService Audio,
    ISoundService Sounds,
    INotificationService Notifications,
    IVoiceActivityService VoiceActivity,
    IScreenWatchService ScreenWatch,
    PeerStatsService PeerStats,
    IPeerPlaybackService Playback,
    IHybridSessionFactory SessionFactory,
    IScreenSourceProvider? ScreenSources,
    IAudioAppProvider? AudioApps,
    IMediaCapabilities MediaCapabilities,
    IScreenShareSettingsRepository ScreenShareSettings,
    IDismissedPromptsRepository DismissedPrompts,
    ICoordinatorStateRepository CoordinatorStates,
    IScreenDrawingRepository ScreenDrawing,
    ICameraDeviceProvider? Cameras = null,
    ICameraPreferencesRepository? CameraPreferences = null,
    IScreenAwakeService? ScreenAwake = null,
    IProcessActivityService? ProcessActivity = null,
    Microsoft.Extensions.Logging.ILogger<Client.Application.Sessions.Hybrid.HybridSessionConnection>? ConnectionLogger = null,
    IEncoderRunsRepository? EncoderRuns = null,
    bool StartsCameraWithoutDialog = false);
