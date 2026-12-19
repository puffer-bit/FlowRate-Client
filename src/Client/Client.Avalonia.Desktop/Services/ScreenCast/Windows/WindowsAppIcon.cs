using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Client.Services.ScreenCast.Windows;

/// <summary>
/// The icon of the program a process runs, as Explorer shows it, written as a PNG.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsAppIcon
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ShgfiIcon = 0x100;
    private const uint ShgfiLargeIcon = 0x0;
    private const int MaxPath = 1024;

    public static byte[]? GetPng(uint processId)
    {
        var path = GetExecutablePath(processId);
        if (path == null)
            return null;

        var info = default(ShFileInfo);
        if (SHGetFileInfo(path, 0, ref info, (uint)sizeof(ShFileInfo), ShgfiIcon | ShgfiLargeIcon) == IntPtr.Zero
            || info.Icon == IntPtr.Zero)
            return null;

        try
        {
            return ToPng(info.Icon);
        }
        finally
        {
            DestroyIcon(info.Icon);
        }
    }

    private static string? GetExecutablePath(uint processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
            return null;

        try
        {
            var buffer = stackalloc char[MaxPath];
            var length = MaxPath;
            return QueryFullProcessImageName(process, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static byte[]? ToPng(IntPtr icon)
    {
        if (!GetIconInfo(icon, out var iconInfo))
            return null;

        try
        {
            if (iconInfo.Color == IntPtr.Zero)
                return null;

            BitmapData bitmap;
            if (GetObject(iconInfo.Color, sizeof(BitmapData), &bitmap) == 0 || bitmap.Width <= 0 || bitmap.Height <= 0)
                return null;

            var width = bitmap.Width;
            var height = bitmap.Height;
            var pixels = new byte[width * height * 4];

            var header = new BitmapInfoHeader
            {
                // The header alone, 40 bytes: the struct also keeps room for the color masks after it,
                // and a size Windows does not know makes GetDIBits fail
                Size = 40,
                Width = width,
                Height = -height, // top-down rows
                Planes = 1,
                BitCount = 32,
            };

            var screen = GetDC(IntPtr.Zero);
            try
            {
                fixed (byte* data = pixels)
                {
                    if (GetDIBits(screen, iconInfo.Color, 0, (uint)height, data, &header, 0) == 0)
                        return null;
                }
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
            }

            // An icon without an alpha channel is opaque where it is drawn
            var hasAlpha = false;
            for (var i = 3; i < pixels.Length && !hasAlpha; i += 4)
                hasAlpha = pixels[i] != 0;
            if (!hasAlpha)
                for (var i = 3; i < pixels.Length; i += 4)
                    pixels[i] = 255;

            using var image = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Unpremul);
            using (var frame = image.Lock())
            {
                for (var row = 0; row < height; row++)
                    Marshal.Copy(pixels, row * width * 4, frame.Address + row * frame.RowBytes, width * 4);
            }

            using var stream = new MemoryStream();
            image.Save(stream, PngBitmapEncoderOptions.Default);
            return stream.ToArray();
        }
        finally
        {
            if (iconInfo.Color != IntPtr.Zero)
                DeleteObject(iconInfo.Color);
            if (iconInfo.Mask != IntPtr.Zero)
                DeleteObject(iconInfo.Mask);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        public fixed char DisplayName[260];
        public fixed char TypeName[80];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint HotspotX;
        public uint HotspotY;
        public IntPtr Mask;
        public IntPtr Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapData
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
        // Room for the color table GetDIBits may write after the header
        public fixed uint Colors[3];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(IntPtr process, uint flags, char* name, ref int size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("shell32.dll", EntryPoint = "SHGetFileInfoW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr SHGetFileInfo(string path, uint attributes, ref ShFileInfo info, uint size, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr icon);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetIconInfo(IntPtr icon, out IconInfo info);

    [LibraryImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static partial int GetObject(IntPtr gdiObject, int size, void* buffer);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(IntPtr deviceContext, IntPtr bitmap, uint start, uint lines, void* bits,
        BitmapInfoHeader* info, uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr gdiObject);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr window, IntPtr deviceContext);
}
