using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Client.Avalonia.Styles.Animation;

namespace Client.Avalonia.Controls.Settings;

/// <summary>
/// The body of one settings tab: a scrollable column of <see cref="SettingsHeader"/>s,
/// <see cref="SettingsCard"/>s and whatever else the tab shows, with the same spacing on every tab.
/// Controls marked with <see cref="SearchKeyProperty"/> can be scrolled to by <see cref="ScrollTo"/>.
/// A section, which is everything from a header to the next one, is folded away while its header
/// is collapsed; <see cref="CollapsedSectionsProperty"/> keeps which ones are.
/// </summary>
public class SettingsPage : ItemsControl
{
    /// <summary>
    /// Marks a control of the page as the place of a setting, so that the settings search can show it.
    /// </summary>
    public static readonly AttachedProperty<string?> SearchKeyProperty =
        AvaloniaProperty.RegisterAttached<SettingsPage, Control, string?>("SearchKey");

    /// <summary>
    /// The <see cref="SettingsHeader.SectionKey"/>s of the collapsed sections. Set on whatever hosts
    /// the pages and inherited by them; a page adds and removes keys as its headers are clicked.
    /// A section that is collapsed by default is kept the other way round, as "expanded:" and its key
    /// while it is open.
    /// </summary>
    public static readonly AttachedProperty<ICollection<string>?> CollapsedSectionsProperty =
        AvaloniaProperty.RegisterAttached<SettingsPage, Control, ICollection<string>?>("CollapsedSections", inherits: true);

    static SettingsPage()
    {
        CollapsedSectionsProperty.Changed.AddClassHandler<SettingsPage>((page, _) => page.LoadCollapsedSections());
        SettingsHeader.IsCollapsedProperty.Changed.AddClassHandler<SettingsHeader>((header, _) =>
            header.FindLogicalAncestorOfType<SettingsPage>()?.OnHeaderToggled(header));
    }

    // What keeps each control of a collapsed section hidden. The control is hidden above its own
    // value and bindings, which are back once the entry is disposed of
    private readonly Dictionary<Control, FoldedItem> _folded = new();

    // Set while the page changes its headers itself
    private bool _isLoadingSections;

    // Cleared to fold and unfold at once, when the result has to be there straight away
    private bool _isAnimated = true;

    // Counts the slides to a section: a step of one that has been followed by another does nothing
    private int _slide;

    public static string? GetSearchKey(Control control) => control.GetValue(SearchKeyProperty);

    public static void SetSearchKey(Control control, string? value) => control.SetValue(SearchKeyProperty, value);

    public static ICollection<string>? GetCollapsedSections(Control control) => control.GetValue(CollapsedSectionsProperty);

    public static void SetCollapsedSections(Control control, ICollection<string>? value) =>
        control.SetValue(CollapsedSectionsProperty, value);

    /// <summary>
    /// Scrolls to the control marked with the key and, when it is a <see cref="SettingsRow"/>, flashes it.
    /// A collapsed section the control is in is shown first. The key of a section brings its header
    /// to the top of the page and unfolds the section.
    /// </summary>
    /// <returns>False when the page has no such control, e.g. it is not laid out yet.</returns>
    public bool ScrollTo(string key)
    {
        foreach (var item in Items)
        {
            if (GetSectionHeader(item) is { } header && header.SectionKey == key)
            {
                ScrollToSection(header);
                return true;
            }
        }

        if ((FindMarked(key) ?? FindMarkedInFolded(key)) is not { } control)
            return false;

        if (FindHeader(control) is { IsCollapsed: true } section)
        {
            // The control gets its place in this layout pass, there is no time to unfold it
            _isAnimated = false;
            section.SetCurrentValue(SettingsHeader.IsCollapsedProperty, false);
            _isAnimated = true;
            UpdateLayout();
        }

        control.BringIntoView();
        (control as SettingsRow)?.Highlight();
        return true;
    }

    private Control? FindMarked(string key) => this.GetVisualDescendants().OfType<Control>()
        .FirstOrDefault(control => GetSearchKey(control) == key);

    // A section folded since the page opened has never been laid out, so its rows do not exist yet:
    // it is shown for one layout pass, which is over before anything is drawn
    private Control? FindMarkedInFolded(string key)
    {
        if (_folded.Count == 0)
            return null;

        foreach (var item in _folded.Values)
            item.Dispose();
        UpdateLayout();

        var found = FindMarked(key);

        foreach (var (control, item) in _folded)
            item.Hide(control);
        return found;
    }

    private void ScrollToSection(SettingsHeader header)
    {
        if (header.IsCollapsed)
        {
            _isAnimated = false;
            header.SetCurrentValue(SettingsHeader.IsCollapsedProperty, false);
            _isAnimated = true;
        }

        // Laid out as it is now, so that the place of the header is not one from before the last scroll
        UpdateLayout();

        if (this.FindDescendantOfType<ScrollViewer>() is not { Content: Control content } scroller ||
            header.TranslatePoint(default, content) is not { } position)
        {
            header.BringIntoView();
            return;
        }

        // Measured in the content and not in the view, so asking again for the same section changes nothing
        SlideTo(scroller, position.Y - header.Margin.Top);
    }

    // Slides the page so that the given place of its content is at the top, or as near as the end of
    // the page lets it. One step a frame, as the screen draws them: a timer of its own would now and
    // then move twice in a frame or skip one, and the slide would jerk
    private void SlideTo(ScrollViewer scroller, double y)
    {
        var slide = ++_slide;

        var from = scroller.Offset.Y;
        var to = Math.Clamp(y, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height));

        if (!Motion.IsEnabled || Math.Abs(to - from) < 1 || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            scroller.Offset = scroller.Offset.WithY(to);
            return;
        }

        var duration = Motion.Get(MotionDuration.Medium);
        var easing = Motion.Ease(MotionEase.Standard);
        var clock = Stopwatch.StartNew();

        topLevel.RequestAnimationFrame(Step);

        void Step(TimeSpan _)
        {
            if (slide != _slide)
                return;

            // The offset is set at every step, so it stays where the slide has ended
            var progress = Math.Min(1, clock.Elapsed / duration);
            scroller.Offset = scroller.Offset.WithY(from + (to - from) * easing.Ease(progress));

            if (progress < 1)
                topLevel.RequestAnimationFrame(Step);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LoadCollapsedSections();
    }

    private void LoadCollapsedSections()
    {
        if (GetCollapsedSections(this) is not { } collapsed)
            return;

        _isLoadingSections = true;
        foreach (var item in Items)
        {
            if (GetSectionHeader(item) is { SectionKey: { } key } header)
                header.SetCurrentValue(SettingsHeader.IsCollapsedProperty,
                    header.IsCollapsedByDefault ? !collapsed.Contains(ExpandedKey(key)) : collapsed.Contains(key));
        }
        _isLoadingSections = false;

        // The page opens with its sections as they were left, nothing is seen folding
        FoldSections(false);
    }

    private void OnHeaderToggled(SettingsHeader header)
    {
        if (_isLoadingSections)
            return;

        if (header.SectionKey is { } key && GetCollapsedSections(this) is { } collapsed)
        {
            var kept = header.IsCollapsedByDefault ? ExpandedKey(key) : key;
            if (header.IsCollapsed == header.IsCollapsedByDefault)
                collapsed.Remove(kept);
            else if (!collapsed.Contains(kept))
                collapsed.Add(kept);
        }

        FoldSections(_isAnimated && IsLoaded && Motion.IsEnabled);
    }

    private static string ExpandedKey(string sectionKey) => "expanded:" + sectionKey;

    private void FoldSections(bool isAnimated)
    {
        SettingsHeader? header = null;
        foreach (var item in Items)
        {
            if (GetSectionHeader(item) is { } next)
                header = next;
            else if (item is Control control)
                SetFolded(control, header is { IsCollapsed: true }, isAnimated);
        }
    }

    // A section header can share a top-level row with its search field and counter.
    // That row stays visible while the section below it is folded.
    private static SettingsHeader? GetSectionHeader(object? item) => item as SettingsHeader ??
        (item as Panel)?.Children.OfType<SettingsHeader>().FirstOrDefault();

    private void SetFolded(Control control, bool isFolded, bool isAnimated)
    {
        if (isFolded == _folded.ContainsKey(control))
            return;

        if (!isFolded)
        {
            _folded.Remove(control, out var folded);
            folded!.Dispose();
            Presence.SetIsLeaving(control, false);

            if (isAnimated && control.IsVisible)
                Presence.Play(control, AppearEffect.Unfold);
            return;
        }

        var item = new FoldedItem();
        _folded.Add(control, item);

        if (!isAnimated || !control.IsVisible)
        {
            item.Hide(control);
            return;
        }

        // Hidden only after the fold, and then freed of what the fold has left on it
        Presence.SetLeave(control, LeaveEffect.Fold);
        Presence.SetIsLeaving(control, true);
        item.Timer = DispatcherTimer.RunOnce(() =>
        {
            item.Hide(control);
            Presence.SetIsLeaving(control, false);
        }, Presence.LeaveTime);
    }

    // The header of the section the control is in: the control itself when it is a header
    private SettingsHeader? FindHeader(Control control)
    {
        Visual? item = control;
        while (item != null && !ReferenceEquals((item as Control)?.Parent, this))
            item = item.GetVisualParent();

        SettingsHeader? header = null;
        foreach (var candidate in Items)
        {
            if (GetSectionHeader(candidate) is { } next)
                header = next;
            if (ReferenceEquals(candidate, item))
                return header;
        }

        return null;
    }

    private sealed class FoldedItem : IDisposable
    {
        public IDisposable? Timer { get; set; }

        private IDisposable? _hidden;

        public void Hide(Control control) =>
            _hidden = control.SetValue(IsVisibleProperty, false, BindingPriority.Animation);

        public void Dispose()
        {
            Timer?.Dispose();
            Timer = null;
            _hidden?.Dispose();
            _hidden = null;
        }
    }
}
