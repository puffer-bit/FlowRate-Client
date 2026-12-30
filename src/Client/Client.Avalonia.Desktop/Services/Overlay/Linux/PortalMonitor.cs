using System;
using System.Collections.Generic;
using Avalonia;
using Client.Application.Ports;

namespace Client.Services.Overlay.Linux;

/// <summary>Finds the monitor the user picked in the dialog of the desktop portal, which does not name it.</summary>
internal static class PortalMonitor
{
    // The compositor and X11 round the scaled sizes each in its own way
    private const double Tolerance = 2;

    /// <param name="screens">The monitors in the pixels of X11.</param>
    /// <returns>
    /// The index of the monitor, or null when a window was picked or when it cannot be told for sure: marks on a wrong
    /// monitor are worse than none.
    /// </returns>
    public static int? Find(PipeWireVideoInput input, IReadOnlyList<PixelRect> screens)
    {
        if (input.Kind == PipeWireSourceKind.Window || input.Width <= 0 || input.Height <= 0)
            return null;

        int? found = null;

        for (var i = 0; i < screens.Count; i++)
        {
            if (!Matches(input, screens[i]))
                continue;

            if (found != null)
                return null;

            found = i;
        }

        return found;
    }

    // With a scaled desktop X11 may count in larger units than the compositor, the same number of times for the
    // position as for the size
    private static bool Matches(PipeWireVideoInput input, PixelRect screen)
    {
        var scale = (double)screen.Width / input.Width;

        return IsNear(input.Height * scale, screen.Height) &&
               (input.Position is not { } position ||
                IsNear(position.X * scale, screen.X) && IsNear(position.Y * scale, screen.Y));
    }

    private static bool IsNear(double left, double right) => Math.Abs(left - right) <= Tolerance;
}
