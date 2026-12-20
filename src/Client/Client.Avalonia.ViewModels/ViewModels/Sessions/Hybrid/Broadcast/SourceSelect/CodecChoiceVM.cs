using System;
using System.Collections.Generic;
using System.Linq;
using Client.Application.Ports;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Tools.AppInfo;
using ReactiveUI;
using Shared.Models.Media;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The codec a share goes out in and the resending of lost packets, with what is known of each codec here:
/// whether it can be sent, who can play it, and how its encoder copes.
/// </summary>
public sealed class CodecChoiceVM : ReactiveObject
{
    private readonly IMediaCapabilities? _mediaCapabilities;
    private readonly VideoCodec _sessionCodec;
    private readonly IReadOnlyList<EncoderRun> _encoderRuns;
    private readonly Func<VideoCodec, int>? _countCannotDecode;
    private readonly bool _isCameraMode;

    // The codecs that can be sent from here with their encoders
    private readonly IReadOnlyList<CodecCandidate> _codecCandidates;

    // The options of the running share, while the dialog changes it
    private readonly ScreenShareSettings _openedWith;
    private readonly bool _isChangingShare;

    // From then on the advice only marks a codec and never selects it
    private bool _isCodecPicked;

    public IReadOnlyList<VideoCodecOptionVM> Codecs { get; }

    /// <summary>The codec the user picked; until they do, the recommended one.</summary>
    public VideoCodecOptionVM SelectedCodec
    {
        get;
        private set
        {
            if (field == value)
                return;

            this.RaiseAndSetIfChanged(ref field, value);
            foreach (var option in Codecs)
                option.IsSelected = option == value;
            UpdateCodec();
        }
    }

    /// <summary>The server takes the codec and the resending from us; otherwise they are those of the session.</summary>
    public bool CanChooseCodec { get; }

    /// <summary>The codec the picture goes out in: the selected one, or that of the session where there is no choice.</summary>
    public VideoCodec SentCodec => CanChooseCodec ? SelectedCodec.Codec : _sessionCodec;

    /// <summary>The codec the settings keep: a server without the choice leaves the one made elsewhere as it was.</summary>
    public VideoCodec? SettingCodec => CanChooseCodec ? SelectedCodec.Codec : _openedWith.Codec;

    /// <summary>Lost packets are sent again.</summary>
    public bool IsRtxEnabled
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsRestartingShare));
        }
    }

    /// <summary>The running share cannot take the change as it goes: it starts again, and its viewers lose the picture for a moment.</summary>
    public bool IsRestartingShare => _isChangingShare && CanChooseCodec &&
                                     (SentCodec != (_openedWith.Codec ?? _sessionCodec) || IsRtxEnabled != _openedWith.IsRtxEnabled);

    /// <summary>Why the codec cannot be sent from here; null when it can.</summary>
    public string? CodecBlockText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>How many participants cannot play the codec; null when all can.</summary>
    public string? AudienceNote
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>A screen would be encoded by the processor, as no video card here takes the codec.</summary>
    public bool IsEncodedInSoftware
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The encoder takes its bitrate from the video settings, whatever is chosen here.</summary>
    public bool IsBitrateOverridden
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string? EncoderBitrateWarning
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    private VideoSettings VideoSettingsHere => _isCameraMode ? VideoSettings.Current.ForCamera() : VideoSettings.Current;

    /// <param name="openedWith">The options the dialog opens with, normalized.</param>
    /// <param name="isChangingShare">The dialog changes a running share, which keeps the codec it goes out in.</param>
    public CodecChoiceVM(VideoSourceSelectOptions options, ScreenShareSettings openedWith, bool isChangingShare)
    {
        _mediaCapabilities = options.MediaCapabilities;
        _sessionCodec = options.SessionCodec;
        _encoderRuns = options.EncoderRuns;
        _countCannotDecode = options.CountCannotDecode;
        _isCameraMode = options.Cameras != null;
        _openedWith = openedWith;
        _isChangingShare = isChangingShare;
        CanChooseCodec = options.CanChooseCodec;

        Codecs = VideoSending.Codecs(_isCameraMode ? MediaSourceType.Camera : MediaSourceType.Screen)
            .Select(CreateCodecOption).ToArray();
        _codecCandidates = Codecs.Where(option => option.IsAvailable)
            .Select(option => _mediaCapabilities?.GetEncoder(option.Codec, VideoSettingsHere) is { } encoder
                ? new CodecCandidate(option.Codec, encoder)
                : null)
            .OfType<CodecCandidate>().ToArray();
        IsRtxEnabled = openedWith.IsRtxEnabled;
        var saved = Codecs.FirstOrDefault(option => option.Codec == openedWith.Codec);
        _isCodecPicked = saved != null || isChangingShare;
        SelectedCodec = saved ?? Codecs.FirstOrDefault(option => option.Codec == _sessionCodec) ?? Codecs[0];
    }

    /// <summary>
    /// Marks the codec recommended for the height and the rate, and tells what is known of each. Selects it only
    /// until the user picks one.
    /// </summary>
    public void UpdateAdvice(int height, int framerate)
    {
        var advice = _isCameraMode
            ? CodecAdvice.ForCamera(_codecCandidates, _sessionCodec)
            : CodecAdvice.ForScreen(_codecCandidates, height, framerate, _encoderRuns);

        foreach (var option in Codecs)
        {
            var encoder = _codecCandidates.FirstOrDefault(candidate => candidate.Codec == option.Codec)?.Encoder;

            option.IsRecommended = option.Codec == advice;
            option.Details = option.BlockText ?? (encoder == null ? null : CodecAdviceMessages.Describe(encoder,
                _isCameraMode ? null : EncoderRun.Find(_encoderRuns, encoder, height, framerate)));
        }

        if (!_isCodecPicked && Codecs.FirstOrDefault(option => option.IsRecommended) is { } recommended)
            SelectedCodec = recommended;
    }

    private string? BlockTextOf(VideoCodec codec) => _mediaCapabilities == null
        ? null
        : MediaBlockMessages.Get(_mediaCapabilities.GetSendBlock(codec, VideoSettingsHere), codec);

    private VideoCodecOptionVM CreateCodecOption(VideoCodec codec) => new(codec, PickCodec) { BlockText = BlockTextOf(codec) };

    private void PickCodec(VideoCodecOptionVM option)
    {
        _isCodecPicked = true;
        SelectedCodec = option;
    }

    /// <summary>What depends on the codec: whether it can be sent, who can play it, and its encoder.</summary>
    private void UpdateCodec()
    {
        var codec = SentCodec;
        var bitrateOverride = _mediaCapabilities?.GetScreenShareBitrateOverride(codec, VideoSettingsHere);

        IsBitrateOverridden = bitrateOverride != null;
        EncoderBitrateWarning = bitrateOverride == null ? null : Strings.Format("source.bitrate.encoderOverride.message",
            ("encoder", bitrateOverride.Factory));
        CodecBlockText = BlockTextOf(codec);
        AudienceNote = MediaBlockMessages.CannotDecode(_countCannotDecode?.Invoke(codec) ?? 0, codec);

        // Turned off on purpose, the acceleration is no news; nor is a camera, small enough for the processor
        IsEncodedInSoftware = !_isCameraMode && CodecBlockText == null && HardwareAcceleration.IsEnabled &&
                              _mediaCapabilities?.HasHardwareEncoder(codec) == false;
        this.RaisePropertyChanged(nameof(IsRestartingShare));

        // The dialog counts the automatic bitrate by the codec
        this.RaisePropertyChanged(nameof(SentCodec));
    }
}
