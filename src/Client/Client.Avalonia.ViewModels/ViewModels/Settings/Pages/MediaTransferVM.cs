using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Settings;
using Client.Avalonia.Localization;
using Client.Core.Settings;
using Client.Services;
using ReactiveUI;

namespace Client.ViewModels.Settings.Pages;

/// <summary>
/// How streams are received and lost packets are made up for: the part the audio page shows and the one of the
/// video page, saved together.
/// </summary>
public sealed class MediaTransferVM : ReactiveObject
{
    private static readonly MediaTransferSettings Defaults = new();

    private readonly IMediaTransferService _service;

    private readonly AutoSave _autoSave;

    public bool IsVideoNackEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsAudioNackEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsFecEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsVoiceDtxEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    // Indexes into the choices below
    public int VideoBufferIndex
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public int VoiceBufferIndex
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public int KeyFrameRequestDelayIndex
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Something of the video part is not as it comes.</summary>
    public bool IsVideoChanged
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public IReadOnlyList<string> VideoBufferChoices { get; } =
        ChoiceTexts(MediaTransferSettings.VideoBufferChoices, "settings.transfer.buffer.automatic");

    public IReadOnlyList<string> VoiceBufferChoices { get; } =
        ChoiceTexts(MediaTransferSettings.VoiceBufferChoices, "settings.transfer.buffer.automatic");

    public IReadOnlyList<string> KeyFrameRequestDelayChoices { get; } =
        ChoiceTexts(MediaTransferSettings.KeyFrameRequestDelayChoices, "settings.transfer.keyFrameDelay.none");

    public MediaTransferVM(IMediaTransferService service)
    {
        _service = service;
        _autoSave = new AutoSave(() => _service.SaveSettingsAsync(Read()), isLoaded: true);
        // In effect since the application started
        Show(MediaTransferSettings.Current);

        _autoSave.SaveOn(this.WatchProperties(nameof(IsVideoNackEnabled), nameof(IsAudioNackEnabled),
                nameof(IsFecEnabled), nameof(IsVoiceDtxEnabled), nameof(VideoBufferIndex), nameof(VoiceBufferIndex),
                nameof(KeyFrameRequestDelayIndex))
            // The first one tells what is there already
            .Skip(1));

        this.WatchProperties(nameof(IsVideoNackEnabled), nameof(VideoBufferIndex), nameof(KeyFrameRequestDelayIndex))
            .Subscribe(_ => UpdateVideoChanged());
        UpdateVideoChanged();
    }

    private void UpdateVideoChanged()
    {
        var settings = Read();
        IsVideoChanged = settings.IsVideoNackEnabled != Defaults.IsVideoNackEnabled
                         || settings.VideoBufferMs != Defaults.VideoBufferMs
                         || settings.KeyFrameRequestDelayMs != Defaults.KeyFrameRequestDelayMs;
    }

    public Task ResetAudioAsync() => ResetAsync(Read() with
    {
        IsAudioNackEnabled = Defaults.IsAudioNackEnabled, IsFecEnabled = Defaults.IsFecEnabled,
        IsVoiceDtxEnabled = Defaults.IsVoiceDtxEnabled, VoiceBufferMs = Defaults.VoiceBufferMs
    });

    public Task ResetVideoAsync() => ResetAsync(Read() with
    {
        IsVideoNackEnabled = Defaults.IsVideoNackEnabled, VideoBufferMs = Defaults.VideoBufferMs,
        KeyFrameRequestDelayMs = Defaults.KeyFrameRequestDelayMs
    });

    private async Task ResetAsync(MediaTransferSettings settings)
    {
        _autoSave.Fill(() => Show(settings));
        await _service.SaveSettingsAsync(settings);
    }

    private void Show(MediaTransferSettings settings)
    {
        IsVideoNackEnabled = settings.IsVideoNackEnabled;
        IsAudioNackEnabled = settings.IsAudioNackEnabled;
        IsFecEnabled = settings.IsFecEnabled;
        IsVoiceDtxEnabled = settings.IsVoiceDtxEnabled;
        VideoBufferIndex = IndexOf(MediaTransferSettings.VideoBufferChoices, settings.VideoBufferMs);
        VoiceBufferIndex = IndexOf(MediaTransferSettings.VoiceBufferChoices, settings.VoiceBufferMs);
        KeyFrameRequestDelayIndex = IndexOf(MediaTransferSettings.KeyFrameRequestDelayChoices, settings.KeyFrameRequestDelayMs);
    }

    private MediaTransferSettings Read() => new()
    {
        IsVideoNackEnabled = IsVideoNackEnabled, IsAudioNackEnabled = IsAudioNackEnabled,
        IsFecEnabled = IsFecEnabled, IsVoiceDtxEnabled = IsVoiceDtxEnabled,
        VideoBufferMs = At(MediaTransferSettings.VideoBufferChoices, VideoBufferIndex),
        VoiceBufferMs = At(MediaTransferSettings.VoiceBufferChoices, VoiceBufferIndex),
        KeyFrameRequestDelayMs = At(MediaTransferSettings.KeyFrameRequestDelayChoices, KeyFrameRequestDelayIndex)
    };

    private static int At(IReadOnlyList<int> choices, int index) => choices[Math.Clamp(index, 0, choices.Count - 1)];

    // The closest choice, for a value saved when the list had others
    private static int IndexOf(IReadOnlyList<int> choices, int value) =>
        Enumerable.Range(0, choices.Count).MinBy(index => Math.Abs(choices[index] - value));

    private static string[] ChoiceTexts(IReadOnlyList<int> choices, string zeroKey) => choices
        .Select(value => value == 0 ? Strings.Get(zeroKey) : Strings.Format("settings.transfer.milliseconds", ("value", value)))
        .ToArray();
}
