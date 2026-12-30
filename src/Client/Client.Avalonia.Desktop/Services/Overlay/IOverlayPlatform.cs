using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Client.Services.Overlay;

/// <summary>The windows of the overlay, from the lowest one up. A process has one of each.</summary>
internal enum OverlayRole
{
    /// <summary>The marks and the lines of the viewers.</summary>
    Drawings,
    Members,
    Toasts,

    /// <summary>The one that takes clicks and keys. All the others let them through.</summary>
    Interactive
}

/// <summary>
/// What the overlay needs from the system and Avalonia does not offer. The windows know nothing of the system but this.
/// UI thread.
/// </summary>
internal interface IOverlayPlatform : IAsyncDisposable
{
    /// <summary>The overlay can be kept out of screenshots and screen casts. Without it there must be no overlay in a share.</summary>
    bool CanHideFromCapture { get; }

    /// <summary>To be called right before a window of the overlay is created.</summary>
    /// <returns>To be disposed of as soon as the window is there, or null.</returns>
    IDisposable? BeginCreation() => null;

    /// <summary>
    /// Makes an ordinary window one of the overlay, over fullscreen games. Every role but the interactive one lets the
    /// clicks through and is never active. The interactive one becomes the active window when shown, so that a game lets
    /// go of the pointer, and gives that back to the game when closed. To be called once, before the first show.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window would take the clicks, so it must not be shown.</exception>
    void Prepare(Window window, OverlayRole role);

    /// <summary>
    /// For a window that covers its monitor and takes clicks: keeps it over the panels too, where the system needs to be
    /// told. To be called before the first show.
    /// </summary>
    void MakeFullscreen(Window window);

    /// <summary>
    /// Keeps the window out of the capture. To be called before every show and awaited after it: some systems do that
    /// only to a window that is on the screen, so it has to stay empty until then.
    /// </summary>
    /// <returns>False when the window would be seen in the capture.</returns>
    Task<bool> HideFromCaptureAsync(OverlayRole role, Window window);

    /// <summary>Whether some application, usually a game, keeps every click to itself, wherever the pointer is.</summary>
    bool IsPointerHeld(Window window);
}
