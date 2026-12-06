using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Attenuation;
using Client.Core.Settings;
using ReactiveUI;

namespace Client.ViewModels.Settings.Pages;

/// <summary>
/// The section of the audio page that makes sounds quieter while someone speaks. Every change is applied and stored
/// once the user stops moving a slider for a moment.
/// </summary>
public sealed class AttenuationVM : ReactiveObject, IDisposable
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(300);

    private readonly IAttenuationService _service;
    private CancellationTokenSource? _pendingSave;
    private bool _isLoading = true;

    public AttenuationVM(IAttenuationService service)
    {
        _service = service;
        Media = new AttenuationGroupVM(OnChanged);
        UiSounds = new AttenuationGroupVM(OnChanged);
        System = new AttenuationGroupVM(OnChanged);
    }

    public AttenuationGroupVM Media { get; }
    public AttenuationGroupVM UiSounds { get; }
    public AttenuationGroupVM System { get; }

    /// <summary>Whether this platform can make the system and the other applications quieter.</summary>
    public bool IsSystemSupported => _service.IsSystemSupported;

    /// <summary>Windows may lower the other sounds by itself during a call, on top of ours.</summary>
    public bool IsWindowsHintVisible => IsSystemSupported && OperatingSystem.IsWindows();

    /// <summary>Process names, one per line.</summary>
    public string ExcludedAppsText
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            OnChanged();
        }
    } = "";

    public async Task LoadAsync()
    {
        var settings = await _service.GetAsync();

        _isLoading = true;
        Media.Load(settings.Media);
        UiSounds.Load(settings.UiSounds);
        System.Load(settings.System);
        ExcludedAppsText = string.Join(Environment.NewLine, settings.ExcludedApps);
        _isLoading = false;
    }

    private void OnChanged()
    {
        if (_isLoading)
            return;

        var settings = new AttenuationSettings
        {
            Media = Media.ToSettings(),
            UiSounds = UiSounds.ToSettings(),
            System = System.ToSettings(),
            ExcludedApps = ExcludedAppsText
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToArray()
        };

        _pendingSave?.Cancel();
        var pending = _pendingSave = new CancellationTokenSource();
        _ = SaveAsync(settings, pending.Token);
    }

    private async Task SaveAsync(AttenuationSettings settings, CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(SaveDelay, cancellation);
            await _service.SaveAsync(settings);
        }
        catch (OperationCanceledException)
        {
            // A newer change replaced this one
        }
        catch (Exception)
        {
            // The database is gone: the settings still apply until the application closes
        }
    }

    public void Dispose()
    {
        // A change still waiting is not cancelled: the window may close right after a slider stops
    }
}

public sealed class AttenuationGroupVM : ReactiveObject
{
    private readonly Action _changed;

    public AttenuationGroupVM(Action changed)
    {
        _changed = changed;
    }

    public bool WhenISpeak
    {
        get;
        set { this.RaiseAndSetIfChanged(ref field, value); _changed(); }
    }

    /// <summary>The part of the volume taken away, in percent.</summary>
    public double WhenISpeakPercent
    {
        get;
        set { this.RaiseAndSetIfChanged(ref field, value); _changed(); }
    } = AttenuationSettings.DefaultAmount * 100;

    public bool WhenOthersSpeak
    {
        get;
        set { this.RaiseAndSetIfChanged(ref field, value); _changed(); }
    }

    public double WhenOthersSpeakPercent
    {
        get;
        set { this.RaiseAndSetIfChanged(ref field, value); _changed(); }
    } = AttenuationSettings.DefaultAmount * 100;

    internal void Load(AttenuationGroup group)
    {
        WhenISpeak = group.WhenISpeak;
        WhenISpeakPercent = Math.Round(group.WhenISpeakAmount * 100);
        WhenOthersSpeak = group.WhenOthersSpeak;
        WhenOthersSpeakPercent = Math.Round(group.WhenOthersSpeakAmount * 100);
    }

    internal AttenuationGroup ToSettings() => new()
    {
        WhenISpeak = WhenISpeak,
        WhenISpeakAmount = WhenISpeakPercent / 100,
        WhenOthersSpeak = WhenOthersSpeak,
        WhenOthersSpeakAmount = WhenOthersSpeakPercent / 100
    };
}
