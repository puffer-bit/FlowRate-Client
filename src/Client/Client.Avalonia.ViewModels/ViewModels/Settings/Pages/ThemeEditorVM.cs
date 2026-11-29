using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using Avalonia.Media;
using Client.Avalonia.Localization;
using Client.Avalonia.Styles.Theming;
using Client.Core.Settings.Themes;
using Client.Services;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Settings.Pages;

/// <summary>
/// One color of the theme being edited, as a row of the editor.
/// </summary>
public sealed class ThemeTokenVM : ReactiveObject
{
    private readonly Action<ThemeTokenVM, Color?> _changed;
    private bool _isShowing;

    public ThemeTokenVM(ThemeToken token, Action<ThemeTokenVM, Color?> changed)
    {
        Token = token;
        _changed = changed;
        Title = Strings.Observe($"settings.appearance.token.{token.Key}.title");
        Description = Strings.ObserveOptional($"settings.appearance.token.{token.Key}.description");
        ResetCommand = ReactiveCommand.Create(() => _changed(this, null),
            this.WatchProperty(nameof(IsSet), vm => vm.IsSet));
    }

    public ThemeToken Token { get; }

    public IObservable<string> Title { get; }

    public IObservable<string?> Description { get; }

    /// <summary>
    /// Derived colors follow the others until they are set, and are shown only among the advanced ones.
    /// </summary>
    public bool IsDerived => Token.IsDerived;

    /// <summary>
    /// The color in effect: the one the theme sets, or the one it takes from its base or derives.
    /// </summary>
    public Color Color
    {
        get;
        set
        {
            if (field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            if (!_isShowing)
                _changed(this, value);
        }
    }

    /// <summary>
    /// Whether the theme sets the color itself; such a color can be taken back.
    /// </summary>
    public bool IsSet
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> ResetCommand { get; }

    internal void Show(ThemeColor color, bool isSet)
    {
        _isShowing = true;
        Color = ThemeResources.ToColor(color);
        _isShowing = false;
        IsSet = isSet;
    }
}

/// <summary>
/// The colors of one group of the editor.
/// </summary>
public sealed class ThemeTokenGroupVM : ReactiveObject
{
    public ThemeTokenGroupVM(ThemeTokenGroup group, IReadOnlyList<ThemeTokenVM> tokens)
    {
        Group = group;
        Tokens = tokens;
        Title = Strings.Observe($"settings.appearance.tokenGroup.{group}");
    }

    public ThemeTokenGroup Group { get; }

    public IObservable<string> Title { get; }

    public IReadOnlyList<ThemeTokenVM> Tokens { get; }

    /// <summary>
    /// The rows shown: the base colors, and the derived ones too while the advanced colors are shown.
    /// </summary>
    public IReadOnlyList<ThemeTokenVM> VisibleTokens
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = [];

    public bool HasVisibleTokens => VisibleTokens.Count > 0;

    internal void ShowAdvanced(bool isShown)
    {
        VisibleTokens = isShown ? Tokens : Tokens.Where(token => !token.IsDerived).ToArray();
        this.RaisePropertyChanged(nameof(HasVisibleTokens));
    }
}

/// <summary>
/// The editor of a theme of the user: its name, brightness and every color, grouped as <see cref="ThemeTokens"/>.
/// Every change goes to <c>changed</c> as a new theme; the editor shows back whatever theme it is given.
/// </summary>
public sealed class ThemeEditorVM : ReactiveObject
{
    private readonly Action<ThemeDefinition> _changed;
    private bool _isShowing;

    public ThemeEditorVM(ThemeDefinition theme, Action<ThemeDefinition> changed)
    {
        _changed = changed;
        Theme = theme;
        Groups = ThemeTokens.All
            .GroupBy(token => token.Group)
            .Select(group => new ThemeTokenGroupVM(group.Key,
                group.Select(token => new ThemeTokenVM(token, OnTokenChanged)).ToArray()))
            .ToArray();

        ResetColorsCommand = ReactiveCommand.Create(() =>
            _changed(Theme with { Colors = new Dictionary<string, string>() }));

        this.WatchProperty(nameof(ShowAdvancedColors), vm => vm.ShowAdvancedColors).Subscribe(isShown =>
        {
            foreach (var group in Groups)
                group.ShowAdvanced(isShown);
        });

        Show(theme);
    }

    public ThemeDefinition Theme { get; private set; }

    public string Id => Theme.Id;

    public IReadOnlyList<ThemeTokenGroupVM> Groups { get; }

    public string Name
    {
        get;
        set
        {
            if (field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            if (!_isShowing)
                _changed(Theme with { Name = value.Length > 64 ? value[..64] : value });
        }
    } = "";

    // Index into the brightness choices of the view, in the order of ThemeBrightness
    public int BrightnessIndex
    {
        get;
        set
        {
            if (field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            if (!_isShowing && Enum.IsDefined((ThemeBrightness)value))
                _changed(Theme with { Brightness = (ThemeBrightness)value });
        }
    }

    public bool ShowAdvancedColors
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> ResetColorsCommand { get; }

    /// <summary>
    /// Shows the theme as it now is; the rows keep their place.
    /// </summary>
    public void Show(ThemeDefinition theme)
    {
        Theme = theme;
        var palette = ThemeResolver.Resolve(theme);

        _isShowing = true;
        Name = theme.Name;
        BrightnessIndex = (int)theme.Brightness;
        // A color counts as chosen only where it differs from what the theme would have without it: a copy sets
        // every base color, most of them as the built-in theme has them
        foreach (var token in Groups.SelectMany(group => group.Tokens))
        {
            var key = token.Token.Key;
            var isChosen = ThemeResolver.IsSet(theme, token.Token)
                           && ThemeResolver.Resolve(theme.WithColor(key, null))[key] != palette[key];
            token.Show(palette[key], isChosen);
        }
        _isShowing = false;
    }

    private void OnTokenChanged(ThemeTokenVM token, Color? color)
    {
        if (_isShowing)
            return;

        ThemeColor? value = color is { } picked ? new ThemeColor(picked.R, picked.G, picked.B) : null;
        // Picking the color the theme would have anyway takes the choice back
        if (value is { } chosen && ThemeResolver.Resolve(Theme.WithColor(token.Token.Key, null))[token.Token.Key] == chosen)
            value = null;
        if (value == null && !ThemeResolver.IsSet(Theme, token.Token))
            return;

        _changed(Theme.WithColor(token.Token.Key, value));
    }
}
