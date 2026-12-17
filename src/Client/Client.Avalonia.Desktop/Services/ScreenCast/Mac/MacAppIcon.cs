using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Client.Services.ScreenCast.Mac;

/// <summary>
/// The icon of a running application, as AppKit shows it in the Dock and the switcher of
/// applications, written as a PNG.
/// </summary>
[SupportedOSPlatform("macos")]
internal static partial class MacAppIcon
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    // NSBitmapImageFileTypePNG
    private const nuint PngFileType = 4;

    // The size the icon is drawn at, in points: twice the size of a row icon, for screens of twice the density
    private const double Size = 36;

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect
    {
        public double X, Y, Width, Height;
    }

    // NSRunningApplication and NSBitmapImageRep live in AppKit, which the classes are looked up in
    private static readonly bool HasAppKit =
        NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _);

    public static byte[]? GetPng(uint processId)
    {
        if (!HasAppKit)
            return null;

        // Called off the main thread, where no pool collects what AppKit autoreleases
        var pool = objc_autoreleasePoolPush();
        try
        {
            var application = SendPtrInt(Class("NSRunningApplication"),
                Selector("runningApplicationWithProcessIdentifier:"), (int)processId);
            if (application == IntPtr.Zero)
                return null;

            var image = SendPtr(application, Selector("icon"));
            if (image == IntPtr.Zero)
                return null;

            var rect = new CGRect { Width = Size, Height = Size };
            var cgImage = SendPtrRect(image, Selector("CGImageForProposedRect:context:hints:"), ref rect,
                IntPtr.Zero, IntPtr.Zero);
            if (cgImage == IntPtr.Zero)
                return null;

            var representation = SendPtr(SendPtr(Class("NSBitmapImageRep"), Selector("alloc")),
                Selector("initWithCGImage:"), cgImage);
            if (representation == IntPtr.Zero)
                return null;

            try
            {
                var data = SendPtrUInt(representation, Selector("representationUsingType:properties:"),
                    PngFileType, IntPtr.Zero);
                if (data == IntPtr.Zero)
                    return null;

                var length = (int)SendNUInt(data, Selector("length"));
                var bytes = SendPtr(data, Selector("bytes"));
                if (length <= 0 || bytes == IntPtr.Zero)
                    return null;

                var png = new byte[length];
                Marshal.Copy(bytes, png, 0, length);
                return png;
            }
            finally
            {
                SendVoid(representation, Selector("release"));
            }
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    private static IntPtr Class(string name) => objc_getClass(name);

    private static IntPtr Selector(string name) => sel_registerName(name);

    [LibraryImport(ObjC)]
    private static partial IntPtr objc_autoreleasePoolPush();

    [LibraryImport(ObjC)]
    private static partial void objc_autoreleasePoolPop(IntPtr pool);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr sel_registerName(string name);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr SendPtr(IntPtr receiver, IntPtr selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr SendPtr(IntPtr receiver, IntPtr selector, IntPtr argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr SendPtrInt(IntPtr receiver, IntPtr selector, int argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr SendPtrUInt(IntPtr receiver, IntPtr selector, nuint argument, IntPtr properties);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr SendPtrRect(IntPtr receiver, IntPtr selector, ref CGRect rect, IntPtr context,
        IntPtr hints);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nuint SendNUInt(IntPtr receiver, IntPtr selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SendVoid(IntPtr receiver, IntPtr selector);
}
