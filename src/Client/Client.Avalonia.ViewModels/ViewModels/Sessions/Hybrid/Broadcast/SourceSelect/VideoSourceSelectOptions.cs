using System;
using System.Collections.Generic;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Core.Media;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// What the share dialog opens with. Made by <see cref="ForScreen"/> or <see cref="ForCamera"/>, so a camera
/// never gets the screen sources and a screen never gets the cameras.
/// </summary>
public sealed record VideoSourceSelectOptions
{
    /// <summary>The options the dialog opens with, as they were chosen the last time.</summary>
    public required ScreenShareSettings Settings { get; init; }
    public required IDismissedPromptsRepository DismissedPrompts { get; init; }
    public IMediaCapabilities? MediaCapabilities { get; init; }

    /// <summary>The codec of the session, for a server without a choice and for a camera not set up yet.</summary>
    public VideoCodec SessionCodec { get; init; } = VideoCodec.H264;

    /// <summary>The server takes the codec from us.</summary>
    public bool CanChooseCodec { get; init; }

    /// <summary>How many participants cannot play a codec.</summary>
    public Func<VideoCodec, int>? CountCannotDecode { get; init; }

    /// <summary>How the encoders coped with the shares before.</summary>
    public IReadOnlyList<EncoderRun> EncoderRuns { get; init; } = [];

    public IScreenSourceProvider? ScreenSources { get; init; }
    public IScreenCastClient? ScreenCastClient { get; init; }

    /// <summary>The applications the sound is taken from, where it is chosen by its application.</summary>
    public IAudioAppProvider? AudioApps { get; init; }

    /// <summary>The sound of a share can be captured on this system.</summary>
    public bool CanShareAudio { get; init; }

    /// <summary>What the running share shows, when the dialog changes it, offered again.</summary>
    public VideoInput? SharedInput { get; init; }

    /// <summary>Whether the viewers may draw on the screen, as chosen the last time; null hides the choice.</summary>
    public bool? CanViewersDraw { get; init; }

    /// <summary>The cameras to pick from; null for a screen.</summary>
    public IReadOnlyList<CameraDevice>? Cameras { get; init; }
    public string? SelectedCameraId { get; init; }

    public static VideoSourceSelectOptions ForScreen(ScreenShareSettings settings,
        IDismissedPromptsRepository dismissedPrompts) => new()
    {
        Settings = settings,
        DismissedPrompts = dismissedPrompts
    };

    public static VideoSourceSelectOptions ForCamera(ScreenShareSettings settings,
        IDismissedPromptsRepository dismissedPrompts, IReadOnlyList<CameraDevice> cameras, string? selectedCameraId) => new()
    {
        Settings = settings,
        DismissedPrompts = dismissedPrompts,
        Cameras = cameras,
        SelectedCameraId = selectedCameraId
    };
}
