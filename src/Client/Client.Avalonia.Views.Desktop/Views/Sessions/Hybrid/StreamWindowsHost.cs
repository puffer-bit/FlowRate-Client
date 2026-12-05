using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

/// <summary>
/// Opens and closes the windows of the streams of the session we are in, by where each stream is drawn
/// (<see cref="ScreenStreamVM.Placement"/>): a window for one in a window of its own, none for one on its
/// tile. The windows close with the stream, when the session is left, and with the main window; one closed by
/// the user gives the picture back to its tile. UI thread.
/// </summary>
public sealed class StreamWindowsHost : IDisposable
{
    private readonly Window _main;
    private readonly Dictionary<ScreenStreamVM, StreamWindow> _windows = [];
    private readonly HashSet<ScreenStreamVM> _tracked = [];
    private ActiveHybridSessionVM? _session;

    /// <param name="main">The main window: the windows open on its screen and close with it.</param>
    public StreamWindowsHost(Window main)
    {
        _main = main;
        _main.Closed += OnMainClosed;
    }

    /// <summary>The session we are in now, or null once it is left.</summary>
    public void SetSession(ActiveHybridSessionVM? session)
    {
        if (ReferenceEquals(_session, session))
            return;

        if (_session != null)
        {
            _session.ScreenStreams.CollectionChanged -= OnStreamsChanged;

            foreach (var stream in _tracked.ToList())
                Untrack(stream);
        }

        _session = session;

        if (session == null)
            return;

        session.ScreenStreams.CollectionChanged += OnStreamsChanged;

        foreach (var stream in session.ScreenStreams)
            Track(stream);
    }

    private void OnStreamsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var current = _session?.ScreenStreams.ToHashSet() ?? [];

        foreach (var stream in _tracked.Where(stream => !current.Contains(stream)).ToList())
            Untrack(stream);

        foreach (var stream in current.Where(stream => !_tracked.Contains(stream)))
            Track(stream);
    }

    private void Track(ScreenStreamVM stream)
    {
        if (!_tracked.Add(stream))
            return;

        stream.PropertyChanged += OnStreamPropertyChanged;
        stream.WindowActivationRequested += OnActivationRequested;
        Sync(stream);
    }

    private void Untrack(ScreenStreamVM stream)
    {
        if (!_tracked.Remove(stream))
            return;

        stream.PropertyChanged -= OnStreamPropertyChanged;
        stream.WindowActivationRequested -= OnActivationRequested;
        CloseWindow(stream);
    }

    private void OnStreamPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ScreenStreamVM stream && e.PropertyName == nameof(ScreenStreamVM.Placement))
            Sync(stream);
    }

    // From the notice of the status bar: the window comes to the front, restored when minimized
    private void OnActivationRequested(ScreenStreamVM stream)
    {
        if (!_windows.TryGetValue(stream, out var window))
            return;

        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;

        window.Activate();
    }

    private void Sync(ScreenStreamVM stream)
    {
        var placement = stream.Placement;
        _windows.TryGetValue(stream, out var window);

        if (placement == StreamPlacement.Tile)
        {
            CloseWindow(stream);
            return;
        }

        if (window?.Mode == placement)
            return;

        // The other kind of window takes the place of the one there
        PixelPoint? at = window is { WindowState: WindowState.Normal } ? window.Position : null;
        CloseWindow(stream);
        Open(stream, placement, at);
    }

    private void Open(ScreenStreamVM stream, StreamPlacement placement, PixelPoint? at)
    {
        var window = new StreamWindow(stream, placement);
        window.Place(_main, at);
        window.Closed += (_, _) => OnWindowClosed(stream, window);
        _windows[stream] = window;

        // No owner: an owned window would be minimized and hidden along with the main one
        window.Show();
    }

    private void CloseWindow(ScreenStreamVM stream)
    {
        if (_windows.Remove(stream, out var window))
            window.CloseByHost();
    }

    private void OnWindowClosed(ScreenStreamVM stream, StreamWindow window)
    {
        if (_windows.TryGetValue(stream, out var current) && ReferenceEquals(current, window))
            _windows.Remove(stream);

        // Closed by the user: the picture goes back to its tile
        if (!window.IsClosedByHost && stream.Placement == window.Mode)
            stream.ReturnToTileCommand.Execute().Subscribe();
    }

    private void OnMainClosed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        _main.Closed -= OnMainClosed;
        SetSession(null);

        foreach (var stream in _windows.Keys.ToList())
            CloseWindow(stream);
    }
}
