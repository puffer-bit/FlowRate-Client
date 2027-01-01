using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Client.Application.Settings;
using Client.Application.Settings.Search;
using Client.Avalonia.Localization;
using Client.Core.Settings;
using Client.Services;
using Client.Services.HotKeys;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Settings.Pages;

/// <summary>The overlay over the other applications. Every change is in effect at once.</summary>
public sealed class OverlayControlVM : ReactiveObject, ISettingVM, IDisposable
{
    private const double Percent = 100;

    private readonly IOverlaySettingsService _settings;
    private readonly IHotKeysService _hotKeys;
    private readonly AutoSave _autoSave;

    public string Name => SettingText.TabName("overlay");
    public SettingTabType Type => SettingTabType.Overlay;
    public IReadOnlyList<SettingAnchor> Anchors =>
    [
        new("overlay.general", "settings.overlay.section.general"),
        new("overlay.look", "settings.overlay.section.look")
    ];

    public bool IsEnabled => true;

    public IReadOnlyList<SettingSearchEntry> SearchEntries => SettingText.Entries("overlay",
        ("general", ["enabled", "keys"]),
        ("look", ["members", "membersCorner", "notifications", "notificationsCorner", "scale"]));

    public bool IsOverlayEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool ShowsMembers
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Index into the corners of the view, in the order of <see cref="OverlayCorner"/>.</summary>
    public int MembersCornerIndex
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool ShowsNotifications
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>See <see cref="MembersCornerIndex"/>.</summary>
    public int NotificationsCornerIndex
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public double ScalePercent
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = Percent;

    public double MinScalePercent => OverlaySettings.MinScale * Percent;
    public double MaxScalePercent => OverlaySettings.MaxScale * Percent;

    /// <summary>The keys of the clickable overlay, which are set on the Hotkeys tab.</summary>
    public string KeysText => HotKeyGesture.TextOf(_hotKeys.Current, HotKeyAction.ToggleOverlay)
                              ?? Strings.Get("settings.overlay.keys.none");

    public ReactiveCommand<RxVoid, RxVoid> LoadCommand { get; init; }

    public OverlayControlVM(IOverlaySettingsService settings, IHotKeysService hotKeys)
    {
        _settings = settings;
        _hotKeys = hotKeys;
        _autoSave = new AutoSave(() => _settings.SaveSettingsAsync(ToSettings()), isLoaded: false);

        LoadCommand = ReactiveCommand.CreateFromTask(() => _autoSave.LoadAsync(() => Task.FromResult(_settings.Current), Show));
        _autoSave.SaveOn(this.WatchProperties(nameof(IsOverlayEnabled), nameof(ShowsMembers), nameof(MembersCornerIndex),
            nameof(ShowsNotifications), nameof(NotificationsCornerIndex), nameof(ScalePercent)));

        // The size is changed in the overlay as well, and the keys on their own tab
        _settings.SettingsChanged += OnSettingsChanged;
        _hotKeys.SettingsChanged += OnHotKeysChanged;
    }

    public Task ResetAllAsync()
    {
        var defaults = new OverlaySettings();
        _autoSave.Fill(() => Show(defaults));
        return _settings.SaveSettingsAsync(defaults);
    }

    public void Dispose()
    {
        _settings.SettingsChanged -= OnSettingsChanged;
        _hotKeys.SettingsChanged -= OnHotKeysChanged;
    }

    private void OnSettingsChanged() => _autoSave.Fill(() => Show(_settings.Current));

    private void OnHotKeysChanged() => this.RaisePropertyChanged(nameof(KeysText));

    private void Show(OverlaySettings settings)
    {
        IsOverlayEnabled = settings.IsEnabled;
        ShowsMembers = settings.ShowsMembers;
        MembersCornerIndex = (int)settings.MembersCorner;
        ShowsNotifications = settings.ShowsNotifications;
        NotificationsCornerIndex = (int)settings.NotificationsCorner;
        ScalePercent = Math.Round(settings.Scale * Percent);
    }

    private OverlaySettings ToSettings() => new()
    {
        IsEnabled = IsOverlayEnabled,
        ShowsMembers = ShowsMembers,
        MembersCorner = (OverlayCorner)MembersCornerIndex,
        ShowsNotifications = ShowsNotifications,
        NotificationsCorner = (OverlayCorner)NotificationsCornerIndex,
        Scale = ScalePercent / Percent
    };
}
