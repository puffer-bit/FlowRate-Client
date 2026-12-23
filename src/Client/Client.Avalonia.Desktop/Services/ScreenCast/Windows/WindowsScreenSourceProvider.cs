using System;
using System.Collections.Generic;
using System.Linq;
using Client.Core.Media;
using Client.Application.Ports;

namespace Client.Services.ScreenCast.Windows;

public sealed class WindowsScreenSourceProvider : IScreenSourceProvider
{
    public IReadOnlyList<ScreenSource> GetWindows() =>
        NativeWindowHelper.GetOpenWindows().Select(w => new ScreenSource(w.Title, w.Handle, w.ProcessId)).ToList();

    public byte[]? GetAppIcon(uint processId) =>
        OperatingSystem.IsWindows() ? WindowsAppIcon.GetPng(processId) : null;

    public IReadOnlyList<ScreenSource> GetMonitors() =>
        NativeWindowHelper.GetMonitors()
            .Select(m => new ScreenSource($"{m.DeviceName} {m.Width}×{m.Height}", m.Handle))
            .ToList();
}
