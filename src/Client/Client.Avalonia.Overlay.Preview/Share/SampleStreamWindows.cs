using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Client.ViewModels.Sessions.Hybrid;
using Client.Views.Sessions.Hybrid;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>
/// Opens the stream windows of the client by where each picture is drawn. The client has StreamWindowsHost for it,
/// which needs a whole session.
/// </summary>
internal sealed class SampleStreamWindows : IDisposable
{
    private readonly Window _main;
    private readonly HashSet<ScreenStreamVM> _tracked = [];
    private readonly Dictionary<ScreenStreamVM, StreamWindow> _windows = [];

    public SampleStreamWindows(Window main)
    {
        _main = main;
    }

    public void Track(IEnumerable<ScreenStreamVM> streams)
    {
        foreach (var stream in streams)
            if (_tracked.Add(stream))
                stream.PropertyChanged += OnStreamPropertyChanged;
    }

    public void Dispose()
    {
        foreach (var stream in _tracked)
            stream.PropertyChanged -= OnStreamPropertyChanged;

        _tracked.Clear();

        foreach (var stream in _windows.Keys.ToList())
            CloseWindow(stream);
    }

    private void OnStreamPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ScreenStreamVM stream && e.PropertyName == nameof(ScreenStreamVM.Placement))
            Sync(stream);
    }

    private void Sync(ScreenStreamVM stream)
    {
        _windows.TryGetValue(stream, out var current);

        if (stream.Placement == StreamPlacement.Tile)
        {
            CloseWindow(stream);
            return;
        }

        if (current?.Mode == stream.Placement)
            return;

        // The other kind of window takes the place of the one there
        PixelPoint? at = current is { WindowState: WindowState.Normal } ? current.Position : null;
        CloseWindow(stream);

        var window = new StreamWindow(stream, stream.Placement);
        window.Place(_main, at);
        window.Closed += (_, _) => OnWindowClosed(stream, window);
        _windows[stream] = window;
        window.Show();
    }

    private void CloseWindow(ScreenStreamVM stream)
    {
        if (_windows.Remove(stream, out var window))
            window.CloseByHost();
    }

    // Closed by the user: the picture goes back to its tile
    private void OnWindowClosed(ScreenStreamVM stream, StreamWindow window)
    {
        if (window.IsClosedByHost)
            return;

        _windows.Remove(stream);
        stream.ReturnToTileCommand.Execute().Subscribe();
    }
}
