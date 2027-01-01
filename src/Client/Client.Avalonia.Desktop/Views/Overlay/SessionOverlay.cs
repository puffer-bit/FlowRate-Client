using System;
using System.Threading.Tasks;
using Avalonia.Platform;
using Client.Avalonia.Controls.Drawing;
using Client.Services.Overlay;
using Microsoft.Extensions.Logging;

namespace Client.Views.Overlay;

/// <summary>
/// The whole overlay of a session over one monitor: knows its windows and which of them shows what. Another monitor
/// needs another overlay. What goes wrong here stays here, the session goes on without the overlay. UI thread.
/// </summary>
internal sealed partial class SessionOverlay : IDisposable
{
    private readonly Screen _screen;
    private readonly OverlaySession _session;
    private readonly IOverlayPlatform _platform;
    private readonly ILogger _logger;
    private ScreenOverlayWindow? _drawings;
    private MembersOverlayWindow? _members;
    private ToastsOverlayWindow? _notices;
    private InteractiveOverlayWindow? _interactive;
    private bool _isDisposed;

    public SessionOverlay(Screen screen, OverlaySession session, OverlayLook look, IOverlayPlatform platform, ILogger logger)
    {
        _screen = screen;
        _session = session;
        _platform = platform;
        _logger = logger;
        Look = look;
    }

    /// <summary>The clickable overlay takes it when it opens, the rest at once.</summary>
    public OverlayLook Look
    {
        get;
        set
        {
            field = value;

            if (_members != null)
            {
                _members.Corner = value.MembersCorner;
                _members.Scale = value.Scale;
            }

            if (_notices != null)
            {
                _notices.Corner = value.NoticesCorner;
                _notices.Scale = value.Scale;
                _notices.Keys = value.Keys;
            }
        }
    }

    /// <summary>The user picked another size in the clickable overlay. It is up to the listener to put it into <see cref="Look"/>.</summary>
    public event Action<double>? ScaleChanged;

    /// <summary>A part of the overlay could not be shown. Carries why.</summary>
    public event Action<string>? Failed;

    /// <summary>See <see cref="ToastsOverlayWindow.IsPaused"/>.</summary>
    public bool AreNoticesPaused
    {
        get;
        set
        {
            field = value;
            if (_notices != null)
                _notices.IsPaused = value;
        }
    }

    public bool IsInteractiveOpen => _interactive != null;

    /// <summary>From now on the notifications are shown.</summary>
    public void ShowNotices()
    {
        if (_isDisposed || _notices != null)
            return;

        Try(() => _notices = new ToastsOverlayWindow(_screen, _session.Notices, Look.NoticesCorner, Look.Keys, _platform)
        {
            Scale = Look.Scale,
            IsCovered = _interactive != null,
            IsPaused = AreNoticesPaused
        });
    }

    public void HideNotices()
    {
        _notices?.Close();
        _notices = null;
    }

    public async Task ShowMembersAsync()
    {
        if (_isDisposed || _members != null)
            return;

        try
        {
            _members = new MembersOverlayWindow(_screen, _session.Members, Look.MembersCorner, _platform)
            {
                Scale = Look.Scale,
                IsCovered = _interactive != null
            };
            await _members.ShowAsync();
        }
        catch (InvalidOperationException exception)
        {
            Fail(exception);
        }
    }

    public void HideMembers()
    {
        _members?.Close();
        _members = null;
    }

    /// <summary>Shows something of the viewers under the rest of the overlay.</summary>
    public void Draw(Action<ViewerDrawings> draw)
    {
        if (!_isDisposed)
            Try(() => GetDrawings().Show(draw));
    }

    public void ClearDrawings() => _drawings?.Clear();

    /// <summary>Takes away everything one viewer has drawn.</summary>
    public void RemoveDrawingsOf(int userId) => _drawings?.RemoveAuthor(userId);

    /// <summary>Opens the clickable overlay, or closes it when it is open.</summary>
    /// <returns>What is wrong with the open one, or null.</returns>
    public async Task<string?> ToggleInteractiveAsync()
    {
        if (_interactive is { } open)
        {
            open.Close();
            return null;
        }

        if (_isDisposed)
            return null;

        try
        {
            _interactive = CreateInteractive();
            var problem = await _interactive.OpenAsync();
            if (problem != null)
                LogInteractiveProblem(problem);
            return problem;
        }
        catch (InvalidOperationException exception)
        {
            _interactive?.Close();
            Fail(exception);
            return null;
        }
    }

    public void CloseInteractive() => _interactive?.Close();

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        // First: it gives the drawings back to their window
        _interactive?.Close();
        _drawings?.Close();
        HideMembers();
        HideNotices();
    }

    private InteractiveOverlayWindow CreateInteractive()
    {
        var window = new InteractiveOverlayWindow(_screen, _session, Look, _platform);
        window.ScaleChanged += scale => ScaleChanged?.Invoke(scale);
        window.Shown += () =>
        {
            window.Take(GetDrawings().Lend());
            CoverPassive(true);
        };
        // While it is still on the screen, so that nothing blinks
        window.Closing += (_, _) =>
        {
            _drawings?.TakeBack();
            CoverPassive(false);
        };
        window.Closed += (_, _) => _interactive = null;
        return window;
    }

    private ScreenOverlayWindow GetDrawings() => _drawings ??= new ScreenOverlayWindow(_screen, _platform);

    // The clickable overlay shows the members and the notifications itself
    private void CoverPassive(bool isCovered)
    {
        if (_members != null)
            _members.IsCovered = isCovered;
        if (_notices != null)
            _notices.IsCovered = isCovered;
    }

    private void Try(Action show)
    {
        try
        {
            show();
        }
        catch (InvalidOperationException exception)
        {
            Fail(exception);
        }
    }

    private void Fail(InvalidOperationException exception)
    {
        LogFailed(exception);
        Failed?.Invoke(exception.Message);
    }

    [LoggerMessage(LogLevel.Warning, "A part of the overlay could not be shown")]
    private partial void LogFailed(Exception exception);

    [LoggerMessage(LogLevel.Warning, "The clickable overlay: {Problem}")]
    private partial void LogInteractiveProblem(string problem);
}
