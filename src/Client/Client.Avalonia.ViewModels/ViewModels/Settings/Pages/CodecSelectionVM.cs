using System;
using System.Collections.Generic;
using System.Linq;
using Client.Core.Media;
using Client.Core.Settings;
using ReactiveUI;

namespace Client.ViewModels.Settings.Pages;

/// <summary>A saved codec preference and the installed element selected by automatic fallback.</summary>
public sealed class CodecSelectionVM : ReactiveObject
{
    private readonly IReadOnlyList<string> _available;
    private readonly Func<string, IReadOnlyList<CodecParameter>> _getParameters;

    private IReadOnlyList<CodecPropertyOverride> _overrides = [];

    public bool HasOverrides => _overrides.Any(p => p.Factory == EffectiveFactory);

    public void UpdateOverrides(IReadOnlyList<CodecPropertyOverride> overrides)
    {
        _overrides = overrides;
        this.RaisePropertyChanged(nameof(HasOverrides));
    }

    public VideoCodec Codec { get; }
    public string SettingKey { get; }
    public IReadOnlyList<string> Choices { get; }
    public int SelectedIndex
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CanConfigure));
            this.RaisePropertyChanged(nameof(HasOverrides));
        }
    }

    // The choices are Off, then the automatic one, then the elements
    private const int OffIndex = 0;
    private const int AutomaticIndex = 1;

    /// <summary>The saved preference: <see cref="VideoSettings.Off"/>, an element, or null for the automatic one.</summary>
    public string? PreferredFactory => SelectedIndex == OffIndex ? VideoSettings.Off
        : SelectedIndex > AutomaticIndex && SelectedIndex - AutomaticIndex <= _available.Count
            ? _available[SelectedIndex - AutomaticIndex - 1] : null;
    public string? EffectiveFactory => SelectedIndex == OffIndex ? null : PreferredFactory ?? _available.FirstOrDefault();
    public bool CanConfigure => MediaRuntime.IsEnabled && EffectiveFactory is { } factory
        && _getParameters(factory).Count > 0;

    public CodecSelectionVM(VideoCodec codec, bool isEncoder, IReadOnlyList<string> available,
        Func<string, IReadOnlyList<CodecParameter>> getParameters)
    {
        Codec = codec;
        _available = available;
        _getParameters = getParameters;
        var prefix = codec == VideoCodec.H264 ? "" : codec.ToString().ToLowerInvariant();
        var role = isEncoder ? "Encoder" : "Decoder";
        SettingKey = "video." + (prefix.Length == 0 ? role.ToLowerInvariant() : prefix + role);
        // Off on top: a codec turned off is neither sent nor watched, nothing falls back
        Choices = new[] { Client.Avalonia.Localization.Strings.Get("settings.video.off") }
            .Concat(new string?[] { null }.Concat(available).Select(factory => VideoControlVM.ChoiceText(factory, available)))
            .ToArray();
    }

    public void Load(string? preferred, bool softwareOnly = false)
    {
        if (softwareOnly && preferred != VideoSettings.Off)
            preferred = _available.FirstOrDefault(VideoElementNames.IsSoftware);
        SelectedIndex = preferred == VideoSettings.Off ? OffIndex
            : preferred == null ? AutomaticIndex
            : _available.ToList().IndexOf(preferred) is >= 0 and var index ? index + AutomaticIndex + 1 : AutomaticIndex;
    }
}
