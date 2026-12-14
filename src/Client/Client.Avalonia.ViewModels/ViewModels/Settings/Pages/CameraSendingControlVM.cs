using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Settings.Search;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Client.Services;
using Client.ViewModels.Sessions.Hybrid;
using ReactiveUI;
using Shared.Models.Media;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Settings.Pages;

/// <summary>
/// How the camera is sent, where it starts without the dialog that asks for it, as on a phone. Taken when the camera
/// is turned on the next time.
/// </summary>
public sealed class CameraSendingControlVM : ReactiveObject, ISettingVM
{
    public string Name => SettingText.TabName("video");
    public SettingTabType Type => SettingTabType.Video;
    public bool IsEnabled => true;

    public IReadOnlyList<SettingSearchEntry> SearchEntries =>
        SettingText.Entries("video", ("camera", ["cameraCodec", "cameraResending"]),
            ("advanced", ["videoNack", "videoBuffer", "keyFrameDelay"]));

    /// <summary>How the pictures go over a lossy network; null where the application does not set it.</summary>
    public MediaTransferVM? Transfer { get; }

    /// <summary>Tells on the folded advanced section that something in it was changed; null when nothing was.</summary>
    public string? AdvancedNotice => Transfer is { IsVideoChanged: true } ? Strings.Get("settings.video.advanced.changed") : null;

    // Every server that takes a codec from us names this one for a camera
    private static readonly VideoCodec Recommended = VideoSending.Automatic(MediaSourceType.Camera, MediaSettings.Default);

    public IReadOnlyList<VideoCodecOptionVM> Codecs { get; } =
        VideoCodecOptionVM.CreateAll(MediaSourceType.Camera, Recommended);

    private VideoCodecOptionVM RecommendedCodec => Codecs.First(option => option.IsRecommended);

    public VideoCodecOptionVM SelectedCodec
    {
        get;
        set
        {
            // The list clears the selection while it is rebuilt
            if (value == null || field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(BlockText));
            this.RaisePropertyChanged(nameof(IsBlocked));
        }
    }

    public bool IsRtxEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>Why the picked codec cannot be sent from this device; null when it can.</summary>
    public string? BlockText => MediaBlockMessages.Get(
        _capabilities.GetSendBlock(SelectedCodec.Codec, VideoSettings.Current.ForCamera()), SelectedCodec.Codec);

    public bool IsBlocked => BlockText != null;

    public ReactiveCommand<RxVoid, RxVoid> LoadCommand { get; }

    private readonly ICameraPreferencesRepository _preferences;
    private readonly IMediaCapabilities _capabilities;

    // Set while the view model fills its own properties, so that only user changes get saved
    private bool _isUpdating = true;

    public CameraSendingControlVM(ICameraPreferencesRepository preferences, IMediaCapabilities capabilities,
        MediaTransferVM? transfer = null)
    {
        Transfer = transfer;
        _preferences = preferences;
        _capabilities = capabilities;
        SelectedCodec = RecommendedCodec;
        LoadCommand = ReactiveCommand.CreateFromTask(LoadAsync);

        this.WatchProperties(nameof(SelectedCodec), nameof(IsRtxEnabled))
            .Where(_ => !_isUpdating)
            .Select(_ => Observable.FromAsync(SaveAsync))
            .Concat()
            .Subscribe();
        transfer?.WatchProperties(nameof(MediaTransferVM.IsVideoChanged))
            .Subscribe(_ => this.RaisePropertyChanged(nameof(AdvancedNotice)));
    }

    private async Task LoadAsync()
    {
        _isUpdating = true;
        var preferences = await _preferences.GetAsync();
        SelectedCodec = Codecs.FirstOrDefault(option => option.Codec == preferences.Codec) ?? RecommendedCodec;
        IsRtxEnabled = preferences.IsRtxEnabled;
        _isUpdating = false;
    }

    private async Task SaveAsync() => await _preferences.SaveAsync(await _preferences.GetAsync() with
    {
        Codec = SelectedCodec.Codec, IsRtxEnabled = IsRtxEnabled
    });

    public async Task ResetAllAsync()
    {
        _isUpdating = true;
        SelectedCodec = RecommendedCodec;
        IsRtxEnabled = true;
        _isUpdating = false;
        await SaveAsync();
        if (Transfer != null)
            await Transfer.ResetVideoAsync();
    }
}
