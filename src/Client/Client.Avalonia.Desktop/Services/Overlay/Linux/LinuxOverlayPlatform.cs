using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Microsoft.Extensions.Logging;

namespace Client.Services.Overlay.Linux;

/// <summary>The overlay in windows of X11, also under Wayland, with the help of a script in KWin.</summary>
/// <param name="exclusion">Null leaves the windows in the capture.</param>
internal sealed class LinuxOverlayPlatform(KWinCaptureExclusion? exclusion) : IOverlayPlatform
{
    public bool CanHideFromCapture => exclusion != null;

    public static async Task<LinuxOverlayPlatform> StartAsync(ILogger logger) =>
        new(await KWinCaptureExclusion.StartAsync(logger));

    public void Prepare(Window window, OverlayRole role)
    {
        // What the script in KWin finds the window by
        if (exclusion != null)
            X11Properties.SetWmClass(window, ClassOf(role));
        else if (role == OverlayRole.Interactive)
            X11Properties.SetWmClass(window, "flowrate-visible" + KWinCaptureExclusion.ActiveClassSuffix);

        // Before the first show: a window that took even one click would take it from the game
        if (role == OverlayRole.Interactive)
            OverlayWindowNative.DisableAnimations(window);
        else
            OverlayWindowNative.MakePassive(window);
    }

    public void MakeFullscreen(Window window) => window.WindowState = WindowState.FullScreen;

    public Task<bool> HideFromCaptureAsync(OverlayRole role, Window window) =>
        exclusion?.WaitHiddenAsync(ClassOf(role)) ?? Task.FromResult(false);

    public bool IsPointerHeld(Window window) => OverlayWindowNative.IsPointerGrabbed(window);

    public ValueTask DisposeAsync() => exclusion?.DisposeAsync() ?? ValueTask.CompletedTask;

    private static string ClassOf(OverlayRole role) => role switch
    {
        OverlayRole.Drawings => KWinCaptureExclusion.LowestClass,
        OverlayRole.Members => KWinCaptureExclusion.WindowClassPrefix + "members",
        OverlayRole.Toasts => KWinCaptureExclusion.WindowClassPrefix + "toasts",
        OverlayRole.Interactive => KWinCaptureExclusion.WindowClassPrefix.TrimEnd('-') + KWinCaptureExclusion.ActiveClassSuffix,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null)
    };
}
