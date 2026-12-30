using System;
using System.Runtime.InteropServices;

namespace Client.Services.Overlay.Linux;

/// <summary>
/// Keeps Shift from the other X11 applications for a while. Only Shift: whatever else is typed goes where it should. The
/// listener of the hot key still hears it. Used by one thread at a time.
/// </summary>
internal sealed partial class ShiftGrab : IDisposable
{
    private const string LibX11 = "libX11.so.6";
    private const int LeftShift = 50;
    private const int RightShift = 62;
    private const uint AnyModifier = 1 << 15;
    private const int GrabModeAsync = 1;

    private readonly IntPtr _display;
    private readonly nint _root;
    private bool _isGrabbed;

    private ShiftGrab(IntPtr display)
    {
        _display = display;
        _root = XDefaultRootWindow(display);
    }

    public static ShiftGrab? TryCreate()
    {
        var display = XOpenDisplay(IntPtr.Zero);
        return display == IntPtr.Zero ? null : new ShiftGrab(display);
    }

    public void Set(bool isGrabbed)
    {
        if (_isGrabbed == isGrabbed)
            return;

        _isGrabbed = isGrabbed;
        foreach (var key in (ReadOnlySpan<int>)[LeftShift, RightShift])
        {
            if (isGrabbed)
                XGrabKey(_display, key, AnyModifier, _root, false, GrabModeAsync, GrabModeAsync);
            else
                XUngrabKey(_display, key, AnyModifier, _root);
        }

        // Drops the presses it was sent as well; a Shift that is still down stays ours until released
        XSync(_display, true);
    }

    public void Dispose() => XCloseDisplay(_display);

    [LibraryImport(LibX11)]
    private static partial IntPtr XOpenDisplay(IntPtr name);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(IntPtr display);

    [LibraryImport(LibX11)]
    private static partial nint XDefaultRootWindow(IntPtr display);

    [LibraryImport(LibX11)]
    private static partial int XGrabKey(IntPtr display, int keyCode, uint modifiers, nint window,
        [MarshalAs(UnmanagedType.Bool)] bool ownerEvents, int pointerMode, int keyboardMode);

    [LibraryImport(LibX11)]
    private static partial int XUngrabKey(IntPtr display, int keyCode, uint modifiers, nint window);

    [LibraryImport(LibX11)]
    private static partial int XSync(IntPtr display, [MarshalAs(UnmanagedType.Bool)] bool discard);
}
