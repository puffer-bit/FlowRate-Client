using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;

namespace Client.Avalonia.Styles.Animation;

/// <summary>
/// Gives a control the <c>:shown</c> pseudo-class while someone can see it: it is in the visual tree, it and
/// all its ancestors are visible, its window is not minimized (hidden to the tray on Linux is minimized too)
/// and the application is not in the background (Android, a hidden browser tab; not macOS for now, see
/// <c>WatchLifetime</c>).
/// <para>
/// Everything endless that only draws goes by it, as style animations keep ticking on hidden controls and in
/// a minimized window: an endless style animation is written for <c>:shown</c> only
/// (<c>anim:ShownState.Track="True"</c> on the control and <c>Selector="Image.spinning:shown"</c> in the
/// style, which a test checks), and a timer in code is started and stopped by <see cref="Watch"/>.
/// </para>
/// </summary>
public static class ShownState
{
    public const string PseudoClass = ":shown";

    public static readonly AttachedProperty<bool> TrackProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Track", typeof(ShownState));

    // Tracked controls that are in the visual tree now
    private static readonly HashSet<Control> Attached = new();
    private static readonly Dictionary<Control, List<Action<bool>>> Watchers = new();
    private static bool _isInBackground;
    private static bool _isLifetimeWatched;

    static ShownState()
    {
        TrackProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            control.AttachedToVisualTree -= OnAttachedToVisualTree;
            control.DetachedFromVisualTree -= OnDetachedFromVisualTree;
            Detach(control);

            if (e.NewValue is not true)
                return;

            control.AttachedToVisualTree += OnAttachedToVisualTree;
            control.DetachedFromVisualTree += OnDetachedFromVisualTree;
            if (TopLevel.GetTopLevel(control) != null)
                Attach(control);
        });

        // One handler for the whole application instead of a subscription to every ancestor
        Visual.IsVisibleProperty.Changed.AddClassHandler<Visual>((visual, _) =>
        {
            if (Attached.Count == 0)
                return;

            foreach (var control in Snapshot())
            {
                if (visual == control || visual.IsVisualAncestorOf(control))
                    Update(control);
            }
        });

        Window.WindowStateProperty.Changed.AddClassHandler<Window>((window, _) =>
        {
            foreach (var control in Snapshot())
            {
                if (TopLevel.GetTopLevel(control) == window)
                    Update(control);
            }
        });
    }

    public static bool GetTrack(Control control) => control.GetValue(TrackProperty);
    public static void SetTrack(Control control, bool value) => control.SetValue(TrackProperty, value);

    /// <summary>Whether the control has <c>:shown</c> now.</summary>
    public static bool IsShown(Control control) => control.Classes.Contains(PseudoClass);

    /// <summary>
    /// Tracks the control and tells <paramref name="changed"/> whether it is shown: at once, then on every
    /// change. Disposing stops telling; the control stays tracked. UI thread.
    /// </summary>
    public static IDisposable Watch(Control control, Action<bool> changed)
    {
        SetTrack(control, true);

        if (!Watchers.TryGetValue(control, out var watchers))
            Watchers[control] = watchers = new List<Action<bool>>(1);
        watchers.Add(changed);
        changed(IsShown(control));

        return new Unwatch(control, changed);
    }

    private static void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e) => Attach((Control)sender!);

    private static void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e) => Detach((Control)sender!);

    private static void Attach(Control control)
    {
        WatchLifetime();
        Attached.Add(control);
        Update(control);
    }

    private static void Detach(Control control)
    {
        Attached.Remove(control);
        Set(control, false);
    }

    private static void Update(Control control)
    {
        var shown = !_isInBackground;
        Visual? root = null;
        for (Visual? visual = control; visual != null && shown; visual = visual.GetVisualParent())
        {
            shown = visual.IsVisible;
            root = visual;
        }

        if (shown && root is Window { WindowState: WindowState.Minimized })
            shown = false;

        Set(control, shown);
    }

    private static void Set(Control control, bool shown)
    {
        if (IsShown(control) == shown)
            return;

        ((IPseudoClasses)control.Classes).Set(PseudoClass, shown);

        if (!Watchers.TryGetValue(control, out var watchers))
            return;
        foreach (var watcher in watchers.ToArray())
            watcher(shown);
    }

    // A handler may track or untrack controls
    private static Control[] Snapshot()
    {
        var controls = new Control[Attached.Count];
        Attached.CopyTo(controls);
        return controls;
    }

    // Android and a hidden browser tab go to the background with their windows still visible
    private static void WatchLifetime()
    {
        if (_isLifetimeWatched || Application.Current is not { } application)
            return;

        _isLifetimeWatched = true;

        // TODO: Temporary. Avalonia on macOS raises Background when the application loses focus
        // (applicationDidResignActive), not when it is hidden, so everything shown, streams included, froze
        // while another application was used. Until a hidden application is told apart (NSApplication.isHidden
        // or the occlusion state of the window), macOS goes by minimized and hidden windows only, and a hidden
        // application keeps drawing.
        if (OperatingSystem.IsMacOS())
            return;

        if (application.TryGetFeature(typeof(IActivatableLifetime)) is not IActivatableLifetime lifetime)
            return;

        // Other kinds, as a link opened on macOS, do not move the application in or out of the background
        lifetime.Activated += (_, e) =>
        {
            if (e.Kind == ActivationKind.Background)
                SetBackground(false);
        };
        lifetime.Deactivated += (_, e) =>
        {
            if (e.Kind == ActivationKind.Background)
                SetBackground(true);
        };
    }

    private static void SetBackground(bool isInBackground)
    {
        if (_isInBackground == isInBackground)
            return;

        _isInBackground = isInBackground;
        foreach (var control in Snapshot())
            Update(control);
    }

    private sealed class Unwatch(Control control, Action<bool> changed) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (!Watchers.TryGetValue(control, out var watchers))
                return;

            watchers.Remove(changed);
            if (watchers.Count == 0)
                Watchers.Remove(control);
        }
    }
}
