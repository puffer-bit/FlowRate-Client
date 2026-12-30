using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Microsoft.Extensions.Logging;

namespace Client.Services.Overlay.Windows;

/// <summary>The overlay in ordinary topmost windows. Over games in exclusive fullscreen it is not seen.</summary>
/// <param name="hides">False leaves the windows in the capture.</param>
internal sealed partial class WindowsOverlayPlatform(bool hides, ILogger logger) : IOverlayPlatform
{
    // Windows 10 2004: before it the capture shows such a window black instead of leaving it out
    private const int FirstBuildThatHides = 19041;

    private const uint ExcludeFromCapture = 0x11;

    private const int ExtendedStyle = -20;
    private const uint StyleTransparent = 0x20;
    private const uint StyleToolWindow = 0x80;
    private const uint StyleAppWindow = 0x40000;
    private const uint StyleLayered = 0x80000;
    private const uint StyleNoActivate = 0x8000000;

    private const uint LayeredAlpha = 0x2;

    private const uint PosNoSize = 0x1;
    private const uint PosNoMove = 0x2;
    private const uint PosNoActivate = 0x10;
    private const nint TopMost = -1;

    private const int VirtualScreenLeft = 76;
    private const int VirtualScreenTop = 77;
    private const int VirtualScreenWidth = 78;
    private const int VirtualScreenHeight = 79;

    private readonly SortedDictionary<OverlayRole, Window> _windows = [];

    public bool CanHideFromCapture { get; } = hides && OperatingSystem.IsWindowsVersionAtLeast(10, 0, FirstBuildThatHides);

    public void Prepare(Window window, OverlayRole role)
    {
        var handle = HandleOf(window);
        var isPassive = role != OverlayRole.Interactive;

        // Avalonia writes the styles anew when the window changes, but asks for them only then, so the first time is here
        Win32Properties.AddWindowStylesCallback(window, (style, extended) => (style, StylesOf(extended, isPassive)));
        SetWindowLongPtrW(handle, ExtendedStyle, (nint)StylesOf((uint)GetWindowLongPtrW(handle, ExtendedStyle), isPassive));

        if (isPassive)
        {
            // A layered window is not drawn until its opacity is set
            if (!SetLayeredWindowAttributes(handle, 0, 255, LayeredAlpha))
                throw new InvalidOperationException(
                    $"The overlay cannot let the clicks through: error {Marshal.GetLastPInvokeError()}.");
        }
        else
        {
            GiveFocusWhileShown(window, handle);
        }

        _windows[role] = window;
        window.Opened += (_, _) => Restack();
        window.Closed += (_, _) =>
        {
            if (_windows.GetValueOrDefault(role) == window)
                _windows.Remove(role);
        };
    }

    public void MakeFullscreen(Window window) => window.WindowState = WindowState.FullScreen;

    public Task<bool> HideFromCaptureAsync(OverlayRole role, Window window)
    {
        if (!CanHideFromCapture)
            return Task.FromResult(false);

        // The window need not be on the screen for that, and it stays so through hiding and showing
        var handle = HandleOf(window);
        var isHidden = SetWindowDisplayAffinity(handle, ExcludeFromCapture);
        if (!isHidden)
            LogNotHidden(role, Marshal.GetLastPInvokeError());

        return Task.FromResult(isHidden && GetWindowDisplayAffinity(handle, out var affinity) && affinity == ExcludeFromCapture);
    }

    // A game keeps the pointer by confining it to its window
    public bool IsPointerHeld(Window window)
    {
        if (!GetClipCursor(out var clip))
            return false;

        var left = GetSystemMetrics(VirtualScreenLeft);
        var top = GetSystemMetrics(VirtualScreenTop);
        return clip.Left > left || clip.Top > top ||
               clip.Right < left + GetSystemMetrics(VirtualScreenWidth) ||
               clip.Bottom < top + GetSystemMetrics(VirtualScreenHeight);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static uint StylesOf(uint extended, bool isPassive)
    {
        // Neither in the taskbar nor in Alt+Tab
        extended = (extended | StyleToolWindow) & ~StyleAppWindow;
        // Clicks go to the windows of other processes only through a layered window
        return isPassive ? extended | StyleTransparent | StyleLayered | StyleNoActivate : extended;
    }

    private static void GiveFocusWhileShown(Window window, nint handle)
    {
        nint previous = 0;

        window.Opened += (_, _) =>
        {
            previous = GetForegroundWindow();
            TakeForeground(handle);
            // Not every game lets go of the pointer by itself. It confines it again when it becomes active
            ClipCursor(0);
        };
        window.Closing += (_, _) =>
        {
            // Not when the user has switched to something else already
            if (previous != 0 && GetForegroundWindow() == handle)
                SetForegroundWindow(previous);
        };
    }

    // Windows lets only the application in front change it. Sharing the input with that one for a moment counts as being it
    private static void TakeForeground(nint handle)
    {
        // True is enough: the window becomes the one in front a little later, and sharing the input meanwhile would undo it
        if (SetForegroundWindow(handle))
            return;

        var thread = GetCurrentThreadId();
        var front = GetWindowThreadProcessId(GetForegroundWindow(), 0);
        var isAttached = front != 0 && front != thread && AttachThreadInput(thread, front, true);

        SetForegroundWindow(handle);

        if (isAttached)
            AttachThreadInput(thread, front, false);
    }

    // The one shown last would be the highest
    private void Restack()
    {
        foreach (var window in _windows.Values.Where(window => window.IsVisible))
            SetWindowPos(HandleOf(window), TopMost, 0, 0, 0, 0, PosNoSize | PosNoMove | PosNoActivate);
    }

    private static nint HandleOf(Window window) =>
        window.TryGetPlatformHandle()?.Handle ?? throw new InvalidOperationException("The overlay has no window of Windows.");

    [LoggerMessage(LogLevel.Warning, "Windows did not keep the overlay {Role} out of the capture: error {Error}")]
    private partial void LogNotHidden(OverlayRole role, int error);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint window, uint affinity);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowDisplayAffinity(nint window, out uint affinity);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindowLongPtrW(nint window, int index);

    [LibraryImport("user32.dll")]
    private static partial nint SetWindowLongPtrW(nint window, int index, nint value);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, nint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachThreadInput(uint thread, uint to, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClipCursor(out Rect clip);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClipCursor(nint clip);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
