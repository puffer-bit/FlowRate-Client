using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Client.Services.ScreenCast.Windows;

/// <summary>
/// Lists the windows and monitors that can be captured. The calls are source-generated and the
/// callbacks are plain function pointers, so nothing here needs marshalling stubs built at run time.
/// </summary>
internal static unsafe partial class NativeWindowHelper
{
    private const int MaxTitleLength = 256;
    private const int DeviceNameLength = 32;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(delegate* unmanaged<IntPtr, IntPtr, int> callback, IntPtr state);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    private static partial int GetWindowText(IntPtr window, char* text, int maxCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(IntPtr deviceContext, IntPtr clip,
        delegate* unmanaged<IntPtr, IntPtr, Rect*, IntPtr, int> callback, IntPtr state);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumChildWindows(IntPtr parent, delegate* unmanaged<IntPtr, IntPtr, int> callback,
        IntPtr state);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial IntPtr GetWindowLongPtr(IntPtr window, int index);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetWindow(IntPtr window, uint command);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static partial int GetClassName(IntPtr window, char* name, int maxCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr window, Rect* area);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(IntPtr window, uint attribute, void* value, uint size);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr monitor, MonitorInfo* info);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    // MONITORINFOEXW
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        public fixed char Device[DeviceNameLength];
    }

    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExAppWindow = 0x00040000;
    private const uint GwOwner = 4;
    private const uint DwmwaCloaked = 14;
    private const int MaxClassLength = 64;

    // The desktop ("Program Manager") and the taskbar: windows of the shell, not of an application
    private static readonly string[] ShellClasses = ["Progman", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    // Hosts the frames of the Store applications, whose content runs in a process of its own
    private const string FrameHostProcessName = "ApplicationFrameHost";

    /// <param name="ProcessId">The process that draws the window, and plays its sound.</param>
    public sealed record WindowData(string Title, IntPtr Handle, uint ProcessId);

    /// <param name="DeviceName">System name of the display, such as DISPLAY1.</param>
    public sealed record MonitorData(string DeviceName, IntPtr Handle, int Width, int Height);

    public static List<WindowData> GetOpenWindows()
    {
        var windows = new List<WindowData>();
        var state = GCHandle.Alloc(windows);

        try
        {
            EnumWindows(&OnWindow, GCHandle.ToIntPtr(state));
        }
        finally
        {
            state.Free();
        }

        return windows;
    }

    public static List<MonitorData> GetMonitors()
    {
        var monitors = new List<MonitorData>();
        var state = GCHandle.Alloc(monitors);

        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, &OnMonitor, GCHandle.ToIntPtr(state));
        }
        finally
        {
            state.Free();
        }

        return monitors;
    }

    [UnmanagedCallersOnly]
    private static int OnWindow(IntPtr window, IntPtr state)
    {
        // The same rules as the list of Alt+Tab: what is left is a window of an application the user sees
        if (!IsShareable(window))
            return 1;

        var buffer = stackalloc char[MaxTitleLength];
        var length = GetWindowText(window, buffer, MaxTitleLength);

        if (length <= 0)
            return 1;

        var title = new string(buffer, 0, length);

        if (!string.IsNullOrWhiteSpace(title))
            ((List<WindowData>)GCHandle.FromIntPtr(state).Target!).Add(new WindowData(title, window, GetContentProcessId(window)));

        return 1;
    }

    private static bool IsShareable(IntPtr window)
    {
        // WS_VISIBLE alone: the window may still be hidden from the screen, see the cloaking below
        if (!IsWindowVisible(window))
            return false;

        // Hidden by the system although marked visible: Store applications suspended in the background
        // (Settings, Calculator), windows on other virtual desktops and hidden parts of the shell
        int cloaked = 0;
        if (DwmGetWindowAttribute(window, DwmwaCloaked, &cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        var exStyle = (long)GetWindowLongPtr(window, GwlExStyle);
        var asksForTaskbar = (exStyle & WsExAppWindow) != 0;

        // An owned window belongs to another one: dialogs, popups and helper windows of an application,
        // which would list the same application several times. One that asks for the taskbar stays, as in
        // Alt+Tab: the main window of Delphi and some WinForms and Java applications is owned by a hidden one
        if (GetWindow(window, GwOwner) != IntPtr.Zero && !asksForTaskbar)
            return false;

        // Tool windows stay off the taskbar and Alt+Tab: overlays (NVIDIA, Steam), tray popups and
        // floating palettes. A window that asks for the taskbar itself stays
        if ((exStyle & WsExToolWindow) != 0 && !asksForTaskbar)
            return false;

        // Windows of no size that applications keep for their own work
        Rect area;
        if (!GetWindowRect(window, &area) || area.Right - area.Left <= 0 || area.Bottom - area.Top <= 0)
            return false;

        // The desktop and the taskbar
        var className = stackalloc char[MaxClassLength];
        var classLength = GetClassName(window, className, MaxClassLength);
        if (classLength > 0 && Array.IndexOf(ShellClasses, new string(className, 0, classLength)) >= 0)
            return false;

        // The windows of this application: sharing them shows nothing new
        GetWindowThreadProcessId(window, out var processId);
        return processId != (uint)Environment.ProcessId;
    }

    /// <summary>
    /// The process behind a window. A Store application draws into a child window of the frame
    /// host, so the sound comes from the process of that child, not from the host.
    /// </summary>
    private static uint GetContentProcessId(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var processId);

        if (!IsFrameHost(processId))
            return processId;

        var state = new uint[] { processId, 0 };
        var handle = GCHandle.Alloc(state);

        try
        {
            EnumChildWindows(window, &OnChildWindow, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return state[1] != 0 ? state[1] : processId;
    }

    private static bool IsFrameHost(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);

            return process.ProcessName.Equals(FrameHostProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            // The process is gone already
            return false;
        }
    }

    // The state holds the process of the host and receives the first other one among the children
    [UnmanagedCallersOnly]
    private static int OnChildWindow(IntPtr window, IntPtr state)
    {
        var processes = (uint[])GCHandle.FromIntPtr(state).Target!;
        GetWindowThreadProcessId(window, out var processId);

        if (processId == processes[0])
            return 1;

        processes[1] = processId;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int OnMonitor(IntPtr monitor, IntPtr deviceContext, Rect* area, IntPtr state)
    {
        var info = new MonitorInfo { Size = Unsafe.SizeOf<MonitorInfo>() };

        if (!GetMonitorInfo(monitor, &info))
            return 1;

        // \\.\DISPLAY1
        var device = new string(info.Device).TrimStart('\\', '.');

        ((List<MonitorData>)GCHandle.FromIntPtr(state).Target!).Add(new MonitorData(device, monitor,
            info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top));

        return 1;
    }
}
