using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Metadata;

namespace Client.Views.Settings;

/// <summary>
/// Shows the page of the settings tab in <see cref="Page"/>, built with the first of <see cref="Templates"/>
/// that matches it. A page is built once and stays in the tree, hidden while another tab is open: opening
/// its tab again only shows it, with its layout and scroll, instead of styling and laying out a page that
/// was taken out of the tree. <see cref="Prepare"/> builds a page before its tab is opened.
/// </summary>
public sealed class SettingsPageHost : Control
{
    public static readonly StyledProperty<object?> PageProperty =
        AvaloniaProperty.Register<SettingsPageHost, object?>(nameof(Page));

    private readonly Dictionary<object, Control> _views = new();

    [Content]
    public List<IDataTemplate> Templates { get; } = new();

    /// <summary>The view model of the tab to show.</summary>
    public object? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    /// <summary>The page that is shown.</summary>
    public Control? CurrentView { get; private set; }

    /// <summary>
    /// Builds the page of a tab that is not open, hidden, so that opening the tab later finds it styled.
    /// </summary>
    public void Prepare(object page)
    {
        if (_views.ContainsKey(page) || GetOrBuild(page, isShown: false) is not { } view || Bounds.Size == default)
            return;

        // A hidden control is neither templated nor measured, and those are most of what opening a tab
        // costs. The page is shown and laid out at the size it is going to get, and hidden again in the
        // same turn of the dispatcher: nothing is drawn in between, and showing it later finds its
        // templates and measures in place
        view.SetCurrentValue(IsVisibleProperty, true);
        view.Measure(Bounds.Size);
        view.Arrange(new Rect(Bounds.Size));
        view.SetCurrentValue(IsVisibleProperty, false);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property != PageProperty)
            return;

        var view = change.NewValue is { } page ? GetOrBuild(page, isShown: true) : null;
        if (ReferenceEquals(view, CurrentView))
            return;

        // The page that is left keeps its place in the tree, hidden
        CurrentView?.SetCurrentValue(IsVisibleProperty, false);
        CurrentView = view;
        view?.SetCurrentValue(IsVisibleProperty, true);
        // A page built just now is visible from the start, so nothing else tells the layout about it:
        // the first page of a window that was laid out without one would stay empty
        InvalidateMeasure();
    }

    private Control? GetOrBuild(object page, bool isShown)
    {
        if (_views.TryGetValue(page, out var view))
            return view;

        view = Find(page)?.Build(page);
        if (view == null)
            return null;

        view.DataContext = page;
        view.SetCurrentValue(IsVisibleProperty, isShown);
        _views.Add(page, view);
        LogicalChildren.Add(view);
        VisualChildren.Add(view);
        return view;
    }

    private IDataTemplate? Find(object page)
    {
        foreach (var template in Templates)
        {
            if (template.Match(page))
                return template;
        }

        return null;
    }

    // Only the page that is shown counts: hidden ones are skipped by the layout anyway
    protected override Size MeasureOverride(Size availableSize)
    {
        if (CurrentView == null)
            return default;

        CurrentView.Measure(availableSize);
        return CurrentView.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        CurrentView?.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
