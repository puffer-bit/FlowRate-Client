using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Client.Avalonia.Controls.Drawing;
using Client.Services.Overlay;
using Client.ViewModels.Sessions.Hybrid;
using Client.Views.Sessions.Hybrid;
using Client.Views.Shared.Dialogs;
using ReactiveUI;

namespace Client.Views.Overlay;

/// <summary>
/// The overlay the user works in: it covers the monitor and is the active window instead of the game, until closed.
/// </summary>
internal sealed class InteractiveOverlayWindow : OverlayWindow
{
    private static readonly TimeSpan DeactivationTime = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ActivationTimeout = TimeSpan.FromSeconds(1);
    // Enough for a game to notice that it is not the active window
    private static readonly TimeSpan PointerReleaseTime = TimeSpan.FromMilliseconds(300);

    private readonly TaskCompletionSource _activated = new();
    private readonly InteractiveOverlayView _view;
    private readonly IOverlayPlatform _platform;
    private VideoSourceSelectWindowVM? _sourceSelect;
    private bool _isClosing;

    static InteractiveOverlayWindow()
    {
        // A tooltip has a setting of its own instead of the one of its popup
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>((control, _) =>
        {
            if (GetTopLevel(control) is InteractiveOverlayWindow)
                ToolTip.SetShouldUseOverlayLayer(control, true);
        });
    }

    public InteractiveOverlayWindow(Screen screen, OverlaySession session, OverlayLook look, IOverlayPlatform platform)
        : this(new InteractiveOverlayView(), screen, session, look, platform)
    {
    }

    private InteractiveOverlayWindow(InteractiveOverlayView view, Screen screen, OverlaySession session, OverlayLook look,
        IOverlayPlatform platform)
        : base(OverlayRole.Interactive, view, platform)
    {
        _view = view;
        _platform = platform;
        view.Fill(session, look);
        view.Left += Close;
        view.ScaleChanged += changed =>
        {
            Scale = changed;
            ScaleChanged?.Invoke(changed);
        };
        Scale = look.Scale;

        Focusable = true;
        // A dialog brings a window without a place in the taskbar back from the tray. The platform keeps it off there
        ShowInTaskbar = true;
        // Menus are drawn inside: as windows of their own they would be seen in the capture
        Styles.Add(new Style(selector => selector.OfType<Popup>())
        {
            Setters = { new Setter(Popup.ShouldUseOverlayLayerProperty, true) }
        });
        Cover(screen);
        platform.MakeFullscreen(this);

        // Bubbles, so that Escape closes an open menu or dialog first
        AddHandler(KeyDownEvent, OnKeyDown);
        Activated += (_, _) => _activated.TrySetResult();
        // Alt+Tab or a click on another monitor: the user is elsewhere already. Not at once: while the system changes the
        // active window, this one can lose that for a moment and get it back
        Deactivated += (_, _) => DispatcherTimer.RunOnce(CloseIfLeft, DeactivationTime);
        Closing += (_, _) => _isClosing = true;

        // The questions of the session come here while the overlay is open, and go to the main window again after it
        var questions = session.Questions.Select(question => question.RegisterMessageBoxHandler(this)).ToList();
        var sources = session.SelectSources.RegisterHandler(SelectSourceAsync);
        Closed += (_, _) =>
        {
            questions.ForEach(question => question.Dispose());
            sources.Dispose();
        };
    }

    /// <summary>The size of everything in the window, its dialogs and menus included.</summary>
    public double Scale { get; private set; }

    /// <summary>It is on the screen, so what it shows instead of the other overlays can go from them.</summary>
    public event Action? Shown;

    /// <summary>The user picked another size of the overlay, 1 is the usual one.</summary>
    public event Action<double>? ScaleChanged;

    /// <summary>Puts the drawings of the viewers under everything else.</summary>
    public void Take(ViewerDrawings drawings) => _view.Take(drawings);

    /// <returns>What went wrong, or null.</returns>
    public async Task<string?> OpenAsync()
    {
        if (!await ShowUnseenAsync())
        {
            if (!_isClosing)
                Close();
            return "The capture would see the overlay, so it was not opened.";
        }

        Shown?.Invoke();

        await Task.WhenAny(_activated.Task, Task.Delay(ActivationTimeout));

        if (_isClosing)
            return null;
        if (!_activated.Task.IsCompleted)
            return "The system did not make the overlay the active window.";

        await Task.Delay(PointerReleaseTime);
        return !_isClosing && _platform.IsPointerHeld(this) ? "The game still keeps the mouse." : null;
    }

    private void CloseIfLeft()
    {
        // The desktop asks what to share in a window of its own, over this one
        if (!IsActive && _activated.Task.IsCompleted && !_isClosing && _sourceSelect?.IsPicking != true)
            Close();
    }

    private async Task SelectSourceAsync(IInteractionContext<VideoSourceSelectWindowVM, ScreenShareRequest?> interaction)
    {
        _sourceSelect = interaction.Input;

        try
        {
            interaction.SetOutput(await DialogPresenter.Current!.ShowAsync<ScreenShareRequest?>(
                new HybridSourceSelectView(interaction.Input), this, null));
        }
        finally
        {
            _sourceSelect = null;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;

        // The choice of the desktop takes the focus out of the dialog, which then does not hear the key itself
        if (_sourceSelect is { } dialog)
            dialog.CloseCommand.Execute().Subscribe();
        else
            Close();
    }
}
