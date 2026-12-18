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
    public IReadOnlyList<string> Choices
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    private readonly IReadOnlyList<string> _installedChoices;

    // The saved element that this system does not have now; kept, and told of by the last choice
    private string? _missing;

    public int SelectedIndex
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsOff));
            this.RaisePropertyChanged(nameof(CanConfigure));
            this.RaisePropertyChanged(nameof(HasOverrides));
        }
    }

    // The choices are Off, then the automatic one, then the elements
    private const int OffIndex = 0;
    private const int AutomaticIndex = 1;

    /// <summary>The text of the choice that turns the codec off, by which the view marks it.</summary>
    public static string OffText => Client.Avalonia.Localization.Strings.Get("settings.video.off");

    public bool IsOff => SelectedIndex == OffIndex;

    /// <summary>The saved preference: <see cref="VideoSettings.Off"/>, an element, or null for the automatic one.</summary>
    public string? PreferredFactory => SelectedIndex == OffIndex ? VideoSettings.Off
        : SelectedIndex > AutomaticIndex && SelectedIndex - AutomaticIndex <= _available.Count
            ? _available[SelectedIndex - AutomaticIndex - 1]
        : SelectedIndex > AutomaticIndex ? _missing : null;
    public string? EffectiveFactory => SelectedIndex == OffIndex ? null
        : PreferredFactory is { } preferred && preferred != _missing ? preferred : _available.FirstOrDefault();
    /// <summary>The saved preference names an element that this system does not have now.</summary>
    public bool IsMissing(string? preferred) =>
        preferred != null && preferred != VideoSettings.Off && !_available.Contains(preferred);

    /// <summary>Whether the codecs have parameters of their own: not in the browser, where WebCodecs decodes.</summary>
    public static bool HasParameters => Client.Core.ApplicationRuntime.SupportsMedia;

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
        Choices = _installedChoices = new[] { OffText }
            .Concat(new string?[] { null }.Concat(available).Select(factory => VideoControlVM.ChoiceText(factory, available)))
            .ToArray();
    }

    public void Load(string? preferred, bool softwareOnly = false)
    {
        if (softwareOnly && preferred != VideoSettings.Off)
            preferred = _available.FirstOrDefault(VideoElementNames.IsSoftware);

        var missing = IsMissing(preferred) ? preferred : null;
        if (missing != _missing)
        {
            _missing = missing;
            Choices = missing == null ? _installedChoices
                : [.._installedChoices, VideoControlVM.MissingText(missing, _available)];
        }

        SelectedIndex = missing != null ? Choices.Count - 1
            : preferred == VideoSettings.Off ? OffIndex
            : preferred == null ? AutomaticIndex
            : _available.ToList().IndexOf(preferred) is >= 0 and var index ? index + AutomaticIndex + 1 : AutomaticIndex;
    }
}
