using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Client.Services.Overlay;

namespace Client.Views.Overlay;

/// <summary>
/// A transparent window over the others, fullscreen games included, that is not seen in the capture and, unless told
/// otherwise, lets every click through. It has no owner, so it stays while the main window is minimized. UI thread.
/// </summary>
internal abstract class OverlayWindow : Window
{
    private readonly IOverlayPlatform _platform;
    private readonly OverlayRole _role;
    private readonly Control _content;
    private bool _isClosed;
    private bool _isUnseen;

    /// <exception cref="InvalidOperationException">The system cannot show such a window.</exception>
    protected OverlayWindow(OverlayRole role, Control content, IOverlayPlatform platform)
        : this(role, content, platform, platform.BeginCreation())
    {
    }

    // The window of the system is created by the constructor of the base, so the platform is told before that one runs
    private OverlayWindow(OverlayRole role, Control content, IOverlayPlatform platform, IDisposable? creation)
    {
        creation?.Dispose();
        _platform = platform;
        _role = role;
        _content = content;

        Title = "FlowRate overlay";
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = content;
        Closed += (_, _) => _isClosed = true;

        platform.Prepare(this, role);
    }

    /// <summary>Another overlay shows the same for now, so this one stays on the screen empty.</summary>
    public bool IsCovered
    {
        get;
        set
        {
            field = value;
            UpdateContent();
        }
    }

    /// <summary>The whole monitor, its panels included. Before every show: it may have been moved.</summary>
    protected void Cover(Screen screen)
    {
        Position = screen.Bounds.Position;
        Width = screen.Bounds.Width / screen.Scaling;
        Height = screen.Bounds.Height / screen.Scaling;
    }

    /// <summary>
    /// Shows the window, empty until the system confirms that the capture does not see it: an overlay in the stream is worse
    /// than none.
    /// </summary>
    /// <returns>False when the window would be seen there; it is hidden again then.</returns>
    protected async Task<bool> ShowUnseenAsync()
    {
        if (!_platform.CanHideFromCapture)
        {
            Show();
            return true;
        }

        _isUnseen = false;
        UpdateContent();
        var hidden = _platform.HideFromCaptureAsync(_role, this);
        Show();
        var isHidden = await hidden;

        if (_isClosed)
            return false;

        _isUnseen = isHidden;
        UpdateContent();
        if (!isHidden)
            Hide();

        return isHidden;
    }

    // Not IsVisible: the content keeps its size this way
    private void UpdateContent() => _content.Opacity = !IsCovered && (!_platform.CanHideFromCapture || _isUnseen) ? 1 : 0;
}
