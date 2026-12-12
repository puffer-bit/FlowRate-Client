using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Settings.Search;
using Client.Core.Media;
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
            ("transfer", ["videoNack", "videoBuffer", "keyFrameDelay"]));

    /// <summary>How the pictures go over a lossy network; null where the application does not set it.</summary>
    public MediaTransferVM? Transfer { get; }

    // Which codec the automatic choice comes to depends on the session
    public IReadOnlyList<VideoCodecOptionVM> Codecs { get; } = VideoCodecOptionVM.CreateAll(MediaSourceType.Camera, null);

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
    public string? BlockText => SelectedCodec.Codec is { } codec
        ? MediaBlockMessages.Get(_capabilities.GetSendBlock(codec, VideoSettings.Current.ForCamera()), codec)
        : null;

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
        SelectedCodec = Codecs[0];
        LoadCommand = ReactiveCommand.CreateFromTask(LoadAsync);

        this.WatchProperties(nameof(SelectedCodec), nameof(IsRtxEnabled))
            .Where(_ => !_isUpdating)
            .Select(_ => Observable.FromAsync(SaveAsync))
            .Concat()
            .Subscribe();
    }

    private async Task LoadAsync()
    {
        _isUpdating = true;
        var preferences = await _preferences.GetAsync();
        SelectedCodec = Codecs.FirstOrDefault(option => option.Codec == preferences.Codec) ?? Codecs[0];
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
        SelectedCodec = Codecs[0];
        IsRtxEnabled = true;
        _isUpdating = false;
        await SaveAsync();
        if (Transfer != null)
            await Transfer.ResetVideoAsync();
    }
}
