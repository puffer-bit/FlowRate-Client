using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Threading;
using Client.Application.Ports;
using Client.Application.Settings;
using Client.Application.Settings.Search;
using Client.Avalonia.Localization;
using Client.Core;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Services;
using Client.Tools.AppInfo;
using Client.ViewModels.Dialogs;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Settings.Pages;

/// <summary>
/// How shared screens are decoded, shown and encoded.
/// </summary>
public class VideoControlVM : ReactiveObject, ISettingVM
{
    public string Name => SettingText.TabName("video");
    public SettingTabType Type => SettingTabType.Video;
    public IReadOnlyList<SettingAnchor> Anchors => HasNativeCodecs
        ?
        [
            new("video.acceleration", "settings.video.section.acceleration"),
            new("video.presentation", "settings.video.section.presentation"),
            new("video.advanced", "settings.video.section.advanced")
        ]
        :
        [
            new("video.presentation", "settings.video.section.presentation"),
            new("video.advanced", "settings.video.section.advanced")
        ];

    public bool IsEnabled => true;

    /// <summary>All of the media: encoding and the parameters of the codecs as well.</summary>
    public bool IsMediaEnabled => MediaRuntime.IsEnabled;

    /// <summary>Watching: the decoders, H.264 High, presentation and transfer, which the browser has too.</summary>
    public bool IsWatchEnabled => MediaRuntime.IsVideoWatchEnabled;

    /// <summary>
    /// The codecs are the elements of the client itself, so hardware acceleration, zero-copy, the encoders and the
    /// parameters of the codecs apply; the browser decodes by WebCodecs and has none of them.
    /// </summary>
    public bool HasNativeCodecs => ApplicationRuntime.SupportsMedia;

    public IReadOnlyList<SettingSearchEntry> SearchEntries => HasNativeCodecs
        ? SettingText.Entries("video",
            ("acceleration", ["hardwareAcceleration"]),
            ("presentation", ["timedPresentation", "presentationBuffer"]),
            ("decoding", ["decoder", "av1Decoder", "vp8Decoder", "vp9Decoder", "h264HighDecoding", "zeroCopy"]),
            ("encoding", ["encoder", "av1Encoder", "vp8Encoder", "vp9Encoder", "encoderBuffer", "h264HighEncoding"]),
            ("transfer", ["videoNack", "videoBuffer", "keyFrameDelay"]))
        : SettingText.Entries("video",
            ("presentation", ["timedPresentation", "presentationBuffer"]),
            ("decoding", ["decoder", "av1Decoder", "vp8Decoder", "vp9Decoder", "h264HighDecoding"]),
            ("transfer", ["videoNack", "videoBuffer", "keyFrameDelay"]));

    /// <summary>How the pictures go over a lossy network; null where the application does not set it.</summary>
    public MediaTransferVM? Transfer { get; }

    /// <summary>
    /// The saved choice of hardware acceleration, which applies after a restart. Changing it asks
    /// to restart and puts it back when the user declines.
    /// </summary>
    public bool IsHardwareAccelerationEnabled
    {
        get;
        set
        {
            if (field == value || IsHardwareAccelerationForcedOff)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            if (!_isRevertingAcceleration)
                _ = ConfirmHardwareAccelerationAsync(value);
        }
    } = !HardwareAcceleration.IsForcedOff && !HardwareAcceleration.IsTurnedOffSaved();

    /// <summary>Turned off for this launch by --software-rendering; the switch cannot change that.</summary>
    public bool IsHardwareAccelerationForcedOff => HardwareAcceleration.IsForcedOff;

    /// <summary>Restarts the application, so that a changed acceleration takes effect.</summary>
    public Interaction<RxVoid, RxVoid> RestartApplication { get; } = new();

    private bool _isRevertingAcceleration;

    private async Task ConfirmHardwareAccelerationAsync(bool isEnabled)
    {
        var answer = await ShowMessageBox.Handle(new MessageBoxVM(Icon.Warning, Buttons.OkCancel,
            Strings.Get(isEnabled ? "settings.video.hardwareAcceleration.enableWarning"
                : "settings.video.hardwareAcceleration.disableWarning"),
            Strings.Get("settings.video.hardwareAcceleration.title")));

        if (answer == Result.Ok)
        {
            try
            {
                HardwareAcceleration.Save(isEnabled);
                await RestartApplication.Handle(default);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                                  or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                await ShowMessageBox.Handle(new MessageBoxVM(Icon.Error, Buttons.Ok,
                    Strings.Format("settings.video.hardwareAcceleration.failed", ("error", exception.Message)),
                    Strings.Get("settings.video.hardwareAcceleration.title")));
            }
        }

        // Declined or failed: the switch shows the choice that is still saved
        _isRevertingAcceleration = true;
        IsHardwareAccelerationEnabled = !HardwareAcceleration.IsTurnedOffSaved();
        _isRevertingAcceleration = false;
    }

    private VideoSettings _profiles = new();
    public int VideoTargetIndex
    {
        get;
        set
        {
            if (value is not (0 or 1) || field == value) return;
            _profiles = ToSettings();
            this.RaiseAndSetIfChanged(ref field, value);
            _autoSave.Fill(() => Apply(_profiles));
        }
    }

    public IReadOnlyList<CodecSelectionVM> Encoders { get; }
    public IReadOnlyList<CodecSelectionVM> Decoders { get; }

    // The page shows H.264 apart, with what is its own right under it
    public CodecSelectionVM H264Encoder => Encoders.Single(IsH264);
    public CodecSelectionVM H264Decoder => Decoders.Single(IsH264);
    public IEnumerable<CodecSelectionVM> OtherEncoders => Encoders.Where(selection => !IsH264(selection));
    public IEnumerable<CodecSelectionVM> OtherDecoders => Decoders.Where(selection => !IsH264(selection));

    private static bool IsH264(CodecSelectionVM selection) => selection.Codec == VideoCodec.H264;

    public Interaction<MessageBoxVM, Result> ShowMessageBox { get; } = new();
    private bool _isCodecSettingsWarningAcknowledged;

    public async Task<CodecSettingsVM?> OpenCodecSettingsAsync(CodecSelectionVM selection)
    {
        if (!selection.CanConfigure)
            return null;
        if (!_isCodecSettingsWarningAcknowledged)
        {
            var answer = await ShowMessageBox.Handle(new MessageBoxVM(Icon.Warning, Buttons.OkCancel,
                Strings.Get("settings.video.codecSettings.warning"),
                Strings.Get("settings.video.codecSettings.title")));
            if (answer != Result.Ok)
                return null;
            try
            {
                await SaveSettingsAsync(() => ToSettings() with { IsCodecSettingsWarningAcknowledged = true });
                _isCodecSettingsWarningAcknowledged = true;
            }
            catch (Exception)
            {
                await ShowMessageBox.Handle(new MessageBoxVM(Icon.Error, Buttons.Ok,
                    Strings.Get("settings.video.codecSettings.saveFailed"),
                    Strings.Get("settings.video.codecSettings.title")));
                return null;
            }
        }
        return CreateCodecSettings(selection);
    }

    private void UpdateOverrideIndicators()
    {
        foreach (var selection in Encoders.Concat(Decoders))
            selection.UpdateOverrides(_codecOverrides);
    }

    public CodecSettingsVM? CreateCodecSettings(CodecSelectionVM selection)
    {
        if (!selection.CanConfigure || selection.EffectiveFactory is not { } factory)
            return null;
        return new CodecSettingsVM(factory, _mediaCapabilities.GetCodecParameters(factory), _codecOverrides,
            values => SaveOverridesAsync(factory, values));
    }

    private async Task SaveOverridesAsync(string factory, IReadOnlyList<CodecPropertyOverride> values)
    {
        await _saveLock.WaitAsync();
        try
        {
            var combined = _codecOverrides.Where(p => p.Factory != factory).Concat(values).ToArray();
            var current = ToSettings();
            var updated = VideoTargetIndex == 1
                ? current with { Camera = current.ForCamera() with { CodecOverrides = combined } }
                : current with { CodecOverrides = combined };
            await _videoService.SaveSettingsAsync(updated);
            _profiles = updated;
            _codecOverrides = combined;
            UpdateOverrideIndicators();
            UpdateAdvancedNotice();
        }
        finally { _saveLock.Release(); }
    }

    public bool IsZeroCopyEnabled
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsZeroCopyStatusShown));
        }
    }

    // The row folds and unfolds itself, so the browser hides it here rather than by its visibility
    public bool IsZeroCopyStatusShown => HasNativeCodecs && IsZeroCopyEnabled;

    /// <summary>H.264 goes out in High where the encoder and the server can.</summary>
    public bool IsH264HighEncodingEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>Streams in H.264 High are watched here.</summary>
    public bool IsH264HighDecodingEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    public bool IsTimedPresentationEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    // Index into FrameBufferChoices
    public int PresentationBufferIndex
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    // Index into FrameBufferChoices
    public int EncoderBufferIndex
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The ways without copying this computer has, or why there are none.</summary>
    public string ZeroCopyStatus
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = "";

    /// <summary>
    /// What the folded advanced section has to tell: that a picked encoder or decoder is gone, or else that
    /// something in it was changed, for screens or cameras. Null when all is as it comes.
    /// </summary>
    public string? AdvancedNotice
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsAdvancedWarning
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    private static readonly VideoSettings Defaults = new();

    private void UpdateAdvancedNotice()
    {
        var screen = Combine();
        VideoSettings[] profiles = [screen, screen.ForCamera()];

        IsAdvancedWarning = IsWatchEnabled && profiles.Any(profile =>
            (IsMediaEnabled && Encoders.Any(encoder => encoder.IsMissing(profile.GetEncoder(encoder.Codec))))
            || Decoders.Any(decoder => decoder.IsMissing(profile.GetDecoder(decoder.Codec))));
        AdvancedNotice = IsAdvancedWarning ? Strings.Get("settings.video.advanced.missing")
            : Transfer is { IsVideoChanged: true } || profiles.Any(IsAdvancedChanged)
                ? Strings.Get("settings.video.advanced.changed")
            : null;
    }

    private bool IsAdvancedChanged(VideoSettings settings) =>
        Encoders.Any(encoder => settings.GetEncoder(encoder.Codec) != null)
        || Decoders.Any(decoder => settings.GetDecoder(decoder.Codec) != null)
        || settings.CodecOverrides.Count > 0
        || settings.IsZeroCopyEnabled != Defaults.IsZeroCopyEnabled
        || settings.IsH264HighEncodingEnabled != Defaults.IsH264HighEncodingEnabled
        || settings.IsH264HighDecodingEnabled != Defaults.IsH264HighDecodingEnabled
        || settings.EncoderBufferMs != Defaults.EncoderBufferMs;

    public IReadOnlyList<string> FrameBufferChoices { get; } = FrameBuffer.Choices
        .Select(milliseconds => milliseconds == FrameBuffer.Automatic
            ? Strings.Get("settings.video.automatic")
            : Strings.Format("settings.transfer.milliseconds", ("value", milliseconds.ToString(CultureInfo.InvariantCulture))))
        .ToList();

    public ReactiveCommand<RxVoid, RxVoid> LoadCommand { get; init; }

    private readonly IVideoService _videoService;
    private readonly IMediaCapabilities _mediaCapabilities;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private IReadOnlyList<CodecPropertyOverride> _codecOverrides = [];

    private async Task SaveSettingsAsync(Func<VideoSettings> settings)
    {
        await _saveLock.WaitAsync();
        try { await _videoService.SaveSettingsAsync(settings()); }
        finally { _saveLock.Release(); }
    }

    private readonly AutoSave _autoSave;

    public VideoControlVM(IVideoService videoService, IMediaCapabilities mediaCapabilities, MediaTransferVM? transfer = null)
    {
        Transfer = transfer;
        _videoService = videoService;
        _mediaCapabilities = mediaCapabilities;

        var codecs = new[] { VideoCodec.H264, VideoCodec.AV1, VideoCodec.VP8, VideoCodec.VP9 };
        Encoders = codecs.Select(codec => CreateSelection(codec, true)).ToArray();
        Decoders = codecs.Select(codec => CreateSelection(codec, false)).ToArray();

        _autoSave = new AutoSave(() => SaveSettingsAsync(ToSettings), isLoaded: false);
        LoadCommand = ReactiveCommand.CreateFromTask(LoadAsync);

        ObserveSettingsChanges();
    }

    private CodecSelectionVM CreateSelection(VideoCodec codec, bool isEncoder)
    {
        var available = !(isEncoder ? IsMediaEnabled : IsWatchEnabled) ? Array.Empty<string>() : isEncoder
            ? _mediaCapabilities.GetScreenShareEncoders(codec)
            : _mediaCapabilities.GetScreenShareDecoders(codec);
        return new CodecSelectionVM(codec, isEncoder, available, _mediaCapabilities.GetCodecParameters);
    }

    private void ObserveSettingsChanges()
    {
        var selections = Encoders.Concat(Decoders)
            .Select(selection => selection.WatchProperties(nameof(CodecSelectionVM.SelectedIndex)).Select(_ => 0));
        var presentation = this.WatchProperties(nameof(IsZeroCopyEnabled), nameof(IsTimedPresentationEnabled),
            nameof(IsH264HighEncodingEnabled), nameof(IsH264HighDecodingEnabled),
            nameof(PresentationBufferIndex), nameof(EncoderBufferIndex)).Select(_ => 0);
        _autoSave.SaveOn(selections.Append(presentation).Merge()
            .Where(_ => !_autoSave.IsPaused && IsWatchEnabled)
            .Do(_ => UpdateAdvancedNotice()));
        Transfer?.WatchProperties(nameof(MediaTransferVM.IsVideoChanged))
            .Where(_ => !_autoSave.IsPaused)
            .Subscribe(_ => UpdateAdvancedNotice());
    }

    // The automatic choice names the element it comes to: the first of the list, in order of preference
    internal static string ChoiceText(string? element, IReadOnlyList<string> available) => element == null
        ? available.Count == 0
            ? Strings.Get("settings.video.automatic")
            : Strings.Format("settings.video.automaticChoice", ("choice", ChoiceText(available[0], available)))
        : VideoElementNames.IsBrowserDecoder(element)
            ? Strings.Get(VideoElementNames.IsSoftware(element) ? "settings.video.choice.browserCpu" : "settings.video.choice.browserGpu")
        : Strings.Format(VideoElementNames.IsSoftware(element) ? "settings.video.choice.cpu" : "settings.video.choice.gpu",
            ("name", VideoElementNames.Of(element)), ("element", element));

    // An element picked before that is gone, with what is used in its place
    internal static string MissingText(string element, IReadOnlyList<string> available) => available.Count == 0
        ? Strings.Format("settings.video.choice.missing", ("element", element))
        : Strings.Format("settings.video.choice.replaced", ("element", element), ("choice", ChoiceText(available[0], available)));

    // What this computer can show without copying, as the screen found out when the window opened
    private static string ZeroCopyStatusText()
    {
        var failed = VideoElementNames.Of(VideoSurfaceSupport.FailedKinds);
        var available = VideoElementNames.Of(VideoSurfaceSupport.Kinds);

        if (failed.Count > 0)
        {
            var ways = string.Join(", ", failed);

            return Strings.Format("settings.video.zeroCopyStatus.failed", ("ways",
                VideoSurfaceSupport.FailureReason is { } reason ? $"{ways} ({reason})" : ways));
        }

        if (available.Count > 0)
            return string.Join(", ", available);

        return Strings.Get(VideoSurfaceSupport.IsProbed
            ? "settings.video.zeroCopyStatus.unavailable"
            : "settings.video.zeroCopyStatus.unknown");
    }

    private Task LoadAsync()
    {
        ZeroCopyStatus = ZeroCopyStatusText();
        return _autoSave.LoadAsync(_videoService.GetSettingsAsync, Apply);
    }

    public async Task ResetAllAsync()
    {
        if (!IsMediaEnabled)
            return;

        var defaults = new VideoSettings { IsCodecSettingsWarningAcknowledged = _isCodecSettingsWarningAcknowledged };

        _autoSave.Fill(() => Apply(defaults));

        await SaveSettingsAsync(() => defaults);
        if (Transfer != null)
            await Transfer.ResetVideoAsync();
    }

    private VideoSettings ToSettings() => _profiles = Combine();

    // The profile on the page together with the other one
    private VideoSettings Combine()
    {
        var selected = ReadSelectedSettings();
        return VideoTargetIndex == 1
            ? _profiles with { Camera = selected, IsCodecSettingsWarningAcknowledged = _isCodecSettingsWarningAcknowledged,
                IsZeroCopyEnabled = selected.IsZeroCopyEnabled,
                IsTimedPresentationEnabled = selected.IsTimedPresentationEnabled,
                PresentationBufferMs = selected.PresentationBufferMs }
            : selected with { Camera = _profiles.Camera };
    }

    private VideoSettings ReadSelectedSettings() => new()
    {
        IsHardwareDecodingEnabled = true,
        CodecOverrides = _codecOverrides,
        IsCodecSettingsWarningAcknowledged = _isCodecSettingsWarningAcknowledged,
        Decoder = Decoder(VideoCodec.H264),
        Av1Decoder = Decoder(VideoCodec.AV1),
        Vp8Decoder = Decoder(VideoCodec.VP8),
        Vp9Decoder = Decoder(VideoCodec.VP9),
        Encoder = Encoder(VideoCodec.H264),
        Av1Encoder = Encoder(VideoCodec.AV1),
        Vp8Encoder = Encoder(VideoCodec.VP8),
        Vp9Encoder = Encoder(VideoCodec.VP9),
        IsZeroCopyEnabled = IsZeroCopyEnabled,
        IsH264HighEncodingEnabled = IsH264HighEncodingEnabled,
        IsH264HighDecodingEnabled = IsH264HighDecodingEnabled,
        IsTimedPresentationEnabled = IsTimedPresentationEnabled,
        PresentationBufferMs = FrameBuffer.FromIndex(PresentationBufferIndex),
        EncoderBufferMs = FrameBuffer.FromIndex(EncoderBufferIndex)
    };

    private void Apply(VideoSettings settings)
    {
        _profiles = settings;
        if (VideoTargetIndex == 1)
            settings = settings.ForCamera();
        _codecOverrides = settings.CodecOverrides;
        _isCodecSettingsWarningAcknowledged = _profiles.IsCodecSettingsWarningAcknowledged;
        UpdateOverrideIndicators();
        foreach (var encoder in Encoders)
            encoder.Load(settings.GetEncoder(encoder.Codec));
        foreach (var decoder in Decoders)
            decoder.Load(settings.GetDecoder(decoder.Codec), !settings.IsHardwareDecodingEnabled);
        IsZeroCopyEnabled = settings.IsZeroCopyEnabled;
        IsH264HighEncodingEnabled = settings.IsH264HighEncodingEnabled;
        IsH264HighDecodingEnabled = settings.IsH264HighDecodingEnabled;
        IsTimedPresentationEnabled = settings.IsTimedPresentationEnabled;
        PresentationBufferIndex = FrameBuffer.IndexOf(settings.PresentationBufferMs);
        EncoderBufferIndex = FrameBuffer.IndexOf(settings.EncoderBufferMs);
        UpdateAdvancedNotice();
    }

    private string? Encoder(VideoCodec codec) => Encoders.Single(selection => selection.Codec == codec).PreferredFactory;
    private string? Decoder(VideoCodec codec) => Decoders.Single(selection => selection.Codec == codec).PreferredFactory;
}
