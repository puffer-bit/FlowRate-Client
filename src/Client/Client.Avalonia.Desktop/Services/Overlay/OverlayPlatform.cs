using System;
using System.Linq;
using System.Threading.Tasks;
using Client.Services.Overlay.Linux;
using Client.Services.Overlay.Mac;
using Client.Services.Overlay.Windows;
using Microsoft.Extensions.Logging;

namespace Client.Services.Overlay;

/// <summary>Picks the implementation for the system the application runs on.</summary>
internal static class OverlayPlatform
{
    /// <summary>
    /// The lines of the viewers may be shown over a shared monitor. Known before the start, which tells for sure:
    /// <see cref="IOverlayPlatform.CanHideFromCapture"/>. Not on macOS yet, where a fullscreen application covers them.
    /// </summary>
    public static bool MayShowDrawings => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && IsKde;

    private static bool IsKde => Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")?
        .Split(':').Contains("KDE", StringComparer.OrdinalIgnoreCase) == true;

    /// <returns>Null where there is no overlay yet.</returns>
    public static async Task<IOverlayPlatform?> StartAsync(ILogger logger) =>
        OperatingSystem.IsLinux() ? await LinuxOverlayPlatform.StartAsync(logger)
        : OperatingSystem.IsWindows() ? new WindowsOverlayPlatform(hides: true, logger)
        : OperatingSystem.IsMacOS() ? new MacOverlayPlatform(hides: true)
        : null;
}
