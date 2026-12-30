using System;
using System.Threading.Tasks;
using Client.Services.Overlay.Linux;
using Client.Services.Overlay.Mac;
using Client.Services.Overlay.Windows;
using Microsoft.Extensions.Logging;

namespace Client.Services.Overlay;

/// <summary>Picks the implementation for the system the application runs on.</summary>
internal static class OverlayPlatform
{
    /// <returns>Null where there is no overlay yet.</returns>
    public static async Task<IOverlayPlatform?> StartAsync(ILogger logger) =>
        OperatingSystem.IsLinux() ? await LinuxOverlayPlatform.StartAsync(logger)
        : OperatingSystem.IsWindows() ? new WindowsOverlayPlatform(hides: true, logger)
        : OperatingSystem.IsMacOS() ? new MacOverlayPlatform(hides: true)
        : null;
}
