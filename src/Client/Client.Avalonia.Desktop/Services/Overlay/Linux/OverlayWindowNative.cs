using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Client.Services.Overlay.Linux;

/// <summary>What an overlay window needs from X11 and Avalonia does not offer.</summary>
internal static partial class OverlayWindowNative
{
    private const string LibX11 = "libX11.so.6";
    private const string LibXext = "libXext.so.6";
    private const int ShapeInput = 2;
    private const int ShapeSet = 0;
    private const int Unsorted = 0;
    private const nint AtomType = 4;
    private const int ReplaceMode = 0;

    private const nuint OverrideRedirectMask = 1 << 9;

    private const int GrabModeAsync = 1;
    private const int GrabSuccess = 0;

    /// <summary>
    /// Makes the window only a picture over the others: every click goes to whatever is under it, and the window
    /// manager leaves it alone, as it does a popup menu: it is not activated, listed or moved, and stays over the
    /// fullscreen windows. To be called before the window is shown.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window would take the clicks, so it must not be shown.</exception>
    public static void MakePassive(Window window)
    {
        var handle = GetHandle(window);
        var display = Connect();

        try
        {
            if (!XShapeQueryExtension(display, out _, out _))
                throw new InvalidOperationException("The X server has no SHAPE extension.");

            XShapeCombineRectangles(display, handle, ShapeInput, 0, 0, IntPtr.Zero, 0, ShapeSet, Unsorted);

            var attributes = new WindowAttributes { OverrideRedirect = 1 };
            XChangeWindowAttributes(display, handle, OverrideRedirectMask, in attributes);

            SetUtilityType(display, handle);

            // Waits for the server, so that the window is not shown before it applies
            XSync(display, false);
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    /// <summary>Shows and closes the window at once, without the animations of KWin. To be called before it is shown.</summary>
    public static void DisableAnimations(Window window)
    {
        var handle = GetHandle(window);
        var display = Connect();

        try
        {
            SetUtilityType(display, handle);
            XSync(display, false);
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    /// <summary>Whether some application, usually a game, keeps every click to itself, wherever the pointer is.</summary>
    public static bool IsPointerGrabbed(Window window)
    {
        var handle = GetHandle(window);
        var display = Connect();

        try
        {
            // The only way to ask is to try
            if (XGrabPointer(display, handle, false, 0, GrabModeAsync, GrabModeAsync, 0, 0, 0) != GrabSuccess)
                return true;

            XUngrabPointer(display, 0);
            return false;
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    // KWin fades in the windows it does not manage and scales in the usual ones, but not the ones of this type
    private static void SetUtilityType(IntPtr display, IntPtr handle)
    {
        nint type = XInternAtom(display, "_NET_WM_WINDOW_TYPE_UTILITY", false);
        XChangeProperty(display, handle, XInternAtom(display, "_NET_WM_WINDOW_TYPE", false), AtomType, 32,
            ReplaceMode, in type, 1);
    }

    private static IntPtr GetHandle(Window window) => window.TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle
        ? handle.Handle
        : throw new InvalidOperationException("The overlay is not an X11 window.");

    // A connection of its own: the one of Avalonia is not exposed
    private static IntPtr Connect()
    {
        var display = XOpenDisplay(IntPtr.Zero);
        return display != IntPtr.Zero ? display : throw new InvalidOperationException("Cannot connect to the X server.");
    }

    [LibraryImport(LibX11)]
    private static partial IntPtr XOpenDisplay(IntPtr name);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(IntPtr display);

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XInternAtom(IntPtr display, string name, [MarshalAs(UnmanagedType.Bool)] bool onlyIfExists);

    [LibraryImport(LibX11)]
    private static partial int XChangeProperty(IntPtr display, IntPtr window, nint property, nint type, int format,
        int mode, in nint data, int count);

    [LibraryImport(LibX11)]
    private static partial int XChangeWindowAttributes(IntPtr display, IntPtr window, nuint mask,
        in WindowAttributes attributes);

    [LibraryImport(LibX11)]
    private static partial int XSync(IntPtr display, [MarshalAs(UnmanagedType.Bool)] bool discard);

    [LibraryImport(LibX11)]
    private static partial int XGrabPointer(IntPtr display, IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool ownerEvents,
        uint eventMask, int pointerMode, int keyboardMode, nint confineTo, nint cursor, nuint time);

    [LibraryImport(LibX11)]
    private static partial int XUngrabPointer(IntPtr display, nuint time);

    [LibraryImport(LibXext)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool XShapeQueryExtension(IntPtr display, out int eventBase, out int errorBase);

    [LibraryImport(LibXext)]
    private static partial void XShapeCombineRectangles(IntPtr display, IntPtr window, int kind, int x, int y,
        IntPtr rectangles, int count, int operation, int ordering);

    // XSetWindowAttributes; an unsigned long of C is a nuint here
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowAttributes
    {
        public nuint BackgroundPixmap, BackgroundPixel, BorderPixmap, BorderPixel;
        public int BitGravity, WinGravity, BackingStore;
        public nuint BackingPlanes, BackingPixel;
        public int SaveUnder;
        public nint EventMask, DoNotPropagateMask;
        public int OverrideRedirect;
        public nuint Colormap, Cursor;
    }
}
