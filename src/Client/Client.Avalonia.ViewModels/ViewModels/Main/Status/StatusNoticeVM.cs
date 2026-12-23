using System;
using System.Windows.Input;
using Client.Avalonia.Localization;
using ReactiveUI;

namespace Client.ViewModels.Main;

/// <summary>
/// A special notice at the left of the status bar: the dev build, a mode of the launch, a winter build, a stream in
/// a window of its own. Shown on the bar while it fits there, else in the menu of the "…" button; clickable in both,
/// unless it is passive: then it only shows its icon and title.
/// </summary>
public sealed class StatusNoticeVM : ReactiveObject
{
    private readonly Func<string> _title;
    private readonly Func<string> _text;

    public StatusNoticeVM(StatusNoticeLevel level, StatusNoticePriority priority, string iconKey, Func<string> title,
        Func<string> text, ICommand? command, bool isShown = false)
    {
        Level = level;
        Priority = priority;
        IconKey = iconKey;
        _title = title;
        _text = text;
        Command = command;
        IsShown = isShown;
        Title = title();
        Text = text();

        // Held as long as the window: the notices live with it
        Strings.LanguageChanged += Refresh;
    }

    /// <summary>How it looks: its color. Has no say in the order.</summary>
    public StatusNoticeLevel Level { get; }

    /// <summary>Where it stands in the row: the notices go by it. Has no say in the color.</summary>
    public StatusNoticePriority Priority { get; }

    /// <summary>On a colored background of its own: purple, green for <see cref="IsRelease"/>.</summary>
    public bool IsSpecial => Level is StatusNoticeLevel.Special or StatusNoticeLevel.Release;

    public bool IsRelease => Level == StatusNoticeLevel.Release;
    public bool IsWarning => Level == StatusNoticeLevel.Warning;
    public bool IsInfo => Level == StatusNoticeLevel.Info;

    /// <summary>
    /// The key of the icon in the resources of the application. Each notice has an icon of its own, in the colors
    /// of its level: with the titles hidden, the icon alone tells which notice it is.
    /// </summary>
    public string IconKey { get; }

    /// <summary>As read at the last <see cref="Refresh"/>: kept while the notice folds away.</summary>
    public string Title { get; private set; }

    /// <summary>What the hover tells under the title.</summary>
    public string Text { get; private set; }

    /// <summary>A line below the text, such as the version of the build; null for none.</summary>
    public string? Detail { get; init; }

    public bool HasDetail => Detail != null;

    /// <summary>
    /// What a click does; null for a notice that <see cref="OffersFullApp"/>, and for a passive one, which has no
    /// hover and no click.
    /// </summary>
    public ICommand? Command { get; }

    /// <summary>
    /// A click opens a card over the notice with its title, its text and the button that downloads the full
    /// application, as the browser version has it.
    /// </summary>
    public bool OffersFullApp { get; init; }

    public bool IsPassive => Command == null && !OffersFullApp;

    /// <summary>The tooltip in the menu of the "…" button: the text, none for a passive notice.</summary>
    public string? Tip => IsPassive ? null : Text;

    public bool IsShown
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The title and the text are read again: what they depend on has changed.</summary>
    public void Refresh()
    {
        Title = _title();
        Text = _text();
        this.RaisePropertyChanged(nameof(Title));
        this.RaisePropertyChanged(nameof(Text));
        this.RaisePropertyChanged(nameof(Tip));
    }
}

/// <summary>The color of a notice, whatever the theme.</summary>
public enum StatusNoticeLevel
{
    /// <summary>On a colored background of its own, as the mark of a dev build.</summary>
    Special,

    /// <summary>As <see cref="Special"/>, in green: the mark of a release build.</summary>
    Release,
    Warning,
    Info,

    /// <summary>In the plain text color of the theme.</summary>
    Hint
}

/// <summary>The order of the notices in the row, the first first; the same within one priority as they were added.</summary>
public enum StatusNoticePriority
{
    /// <summary>The dev build.</summary>
    Special,

    /// <summary>Safe mode, media switched off, rendering without the video card.</summary>
    Warning,

    /// <summary>The browser version, a winter build.</summary>
    Info,

    /// <summary>A stream in a window of its own.</summary>
    Hint
}
