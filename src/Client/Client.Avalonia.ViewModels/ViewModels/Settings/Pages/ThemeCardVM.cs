using System;
using System.Reactive.Linq;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Client.Avalonia.Localization;
using Client.Avalonia.Styles.Theming;
using Client.Core.Settings.Themes;
using ReactiveUI;

namespace Client.ViewModels.Settings.Pages;

/// <summary>
/// The colors a miniature of the main window is drawn with for a theme card. Explicit brushes rather than resources
/// of the theme: a card shows its own theme whatever theme the application is in.
/// </summary>
public sealed class ThemePreviewVM
{
    public ThemePreviewVM(ThemeDefinition theme)
    {
        var palette = ThemeResolver.Resolve(theme);
        IBrush Brush(ThemeToken token) => new ImmutableSolidColorBrush(ThemeResources.ToColor(palette[token.Key]));

        Background = Brush(ThemeTokens.Background);
        Surface = Brush(ThemeTokens.Surface);
        SurfaceRaised = Brush(ThemeTokens.SurfaceRaised);
        Border = Brush(ThemeTokens.SurfaceAlt);
        Accent = Brush(ThemeTokens.Accent);
        TextPrimary = Brush(ThemeTokens.TextPrimary);
        TextSecondary = Brush(ThemeTokens.TextSecondary);
    }

    public IBrush Background { get; }
    public IBrush Surface { get; }
    public IBrush SurfaceRaised { get; }
    public IBrush Border { get; }
    public IBrush Accent { get; }
    public IBrush TextPrimary { get; }
    public IBrush TextSecondary { get; }
}

/// <summary>
/// A card of the theme picker: a built-in theme, a theme of the user, or the choice to follow the system, which
/// shows its dark theme on one side of the diagonal and its light one on the other.
/// </summary>
public sealed class ThemeCardVM : ReactiveObject
{
    public ThemeCardVM(string id)
    {
        Id = id;
    }

    /// <summary>
    /// The id of the theme, or <see cref="ThemeIds.System"/>.
    /// </summary>
    public string Id { get; }

    public bool IsSystem => Id == ThemeIds.System;

    public bool IsCustom => !IsSystem && !ThemeIds.IsBuiltIn(Id);

    public IObservable<string> Name
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = Observable.Return("");

    public ThemePreviewVM? Preview
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The light half of the system card; null for the others.
    /// </summary>
    public ThemePreviewVM? SecondPreview
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool HasSecondPreview => SecondPreview != null;

    // What the card was last drawn from, so an unchanged theme is not drawn again
    private ThemeDefinition? _theme;
    private ThemeDefinition? _secondTheme;

    internal void Show(ThemeDefinition theme, ThemeDefinition? secondTheme = null)
    {
        if (!ReferenceEquals(_theme, theme))
        {
            _theme = theme;
            Preview = new ThemePreviewVM(theme);
            Name = NameOf(theme, IsSystem);
        }

        if (!ReferenceEquals(_secondTheme, secondTheme))
        {
            _secondTheme = secondTheme;
            SecondPreview = secondTheme == null ? null : new ThemePreviewVM(secondTheme);
            this.RaisePropertyChanged(nameof(HasSecondPreview));
        }
    }

    /// <summary>
    /// The name a theme is shown with.
    /// </summary>
    public static IObservable<string> NameOf(ThemeDefinition theme, bool isSystem = false)
    {
        if (isSystem)
            return Strings.Observe("settings.appearance.theme.system");

        return theme.Id switch
        {
            ThemeIds.Dark => Strings.Observe("settings.appearance.theme.dark"),
            ThemeIds.Light => Strings.Observe("settings.appearance.theme.light"),
            _ when theme.Name.Length > 0 => Observable.Return(theme.Name),
            _ => Strings.Observe("settings.appearance.theme.unnamed")
        };
    }
}

/// <summary>
/// A theme to choose for one mode of the system.
/// </summary>
public sealed record ThemeOption(string Id, IObservable<string> Name);
