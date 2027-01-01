using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform;
using Client.Avalonia.Controls.Drawing;
using Client.Services.Overlay;

namespace Client.Views.Overlay;

/// <summary>
/// The drawings of the viewers over a whole monitor. On the screen only while there is something to show.
/// </summary>
internal sealed class ScreenOverlayWindow : OverlayWindow
{
    private readonly Panel _host;
    private readonly ViewerDrawings _drawings = new();
    private readonly Screen _screen;

    public ScreenOverlayWindow(Screen screen, IOverlayPlatform platform) : this(new Panel(), screen, platform)
    {
    }

    private ScreenOverlayWindow(Panel host, Screen screen, IOverlayPlatform platform)
        : base(OverlayRole.Drawings, host, platform)
    {
        _host = host;
        _host.Children.Add(_drawings);
        _screen = screen;
        _drawings.Emptied += HideEmpty;
        Cover(_screen);
    }

    private bool IsLent => _drawings.Parent != _host;

    /// <summary>Shows something of the viewers, wherever the drawings are now.</summary>
    public void Show(Action<ViewerDrawings> draw)
    {
        BringUp();
        draw(_drawings);
    }

    public void Clear() => _drawings.Clear();

    public void RemoveAuthor(int authorId) => _drawings.RemoveAuthor(authorId);

    /// <summary>
    /// Gives the drawings to another window over the same monitor, until <see cref="TakeBack"/>. That one must be on the
    /// screen already, or the drawings would blink. This one waits for them there, empty.
    /// </summary>
    public ViewerDrawings Lend()
    {
        BringUp();
        _host.Children.Remove(_drawings);
        return _drawings;
    }

    public void TakeBack()
    {
        if (!IsLent)
            return;

        (_drawings.Parent as Panel)?.Children.Remove(_drawings);
        _host.Children.Add(_drawings);
        HideEmpty();
    }

    private void HideEmpty()
    {
        if (!IsLent && _drawings.IsEmpty)
            Hide();
    }

    private void BringUp()
    {
        if (IsVisible)
            return;

        Cover(_screen);
        _ = ShowAsync();
    }

    private async Task ShowAsync()
    {
        // Taken away while it was being shown, they are not here to clear
        if (!await ShowUnseenAsync() && !IsLent)
            Clear();
    }
}
