using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Client.Platform;
using Client.Services.Chat;
using Client.ViewModels.Main;

namespace Client.Services.Platform;

/// <summary>
/// Returns the memory native libraries freed to the system once something heavy is over: a call, a video of
/// a chat, or the window being in use. Never during a call, whose threads would wait for it.
/// UI thread.
/// </summary>
internal sealed class MemoryTrimmer : IDisposable
{
    // What is being released goes on releasing for a moment, and several of these often come together
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(5);

    private readonly Window _window;
    private readonly MainWindowVM _mainVM;
    private readonly ChatVideoSession _video;
    private readonly DispatcherTimer _timer;
    private bool _hadVideo;

    public MemoryTrimmer(Window window, MainWindowVM mainVM, ChatVideoSession video)
    {
        _window = window;
        _mainVM = mainVM;
        _video = video;
        _timer = new DispatcherTimer { Interval = Delay };
        _timer.Tick += (_, _) => Trim();

        _window.PropertyChanged += OnWindowPropertyChanged;
        _mainVM.PropertyChanged += OnMainPropertyChanged;
        _video.Changed += OnVideoChanged;
    }

    public void Dispose()
    {
        _timer.Stop();
        _window.PropertyChanged -= OnWindowPropertyChanged;
        _mainVM.PropertyChanged -= OnMainPropertyChanged;
        _video.Changed -= OnVideoChanged;
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty && _window.WindowState == WindowState.Minimized ||
            e.Property == Visual.IsVisibleProperty && !_window.IsVisible)
            Request();
    }

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowVM.HybridSession))
            Dispatcher.UIThread.Post(Request);
    }

    private void OnVideoChanged()
    {
        var hasVideo = _video.Duration > 0;

        if (_hadVideo && !hasVideo)
            Request();

        _hadVideo = hasVideo;
    }

    private void Request()
    {
        _timer.Stop();
        _timer.Start();
    }

    private void Trim()
    {
        _timer.Stop();

        // The end of the call asks again
        if (_mainVM.HybridSession == null)
            Task.Run(NativeMemory.Trim);
    }
}
