using System;
using Avalonia;
using Client.GStreamer.Loader;
using Microsoft.Extensions.Logging;
using ReactiveUI.Avalonia;

namespace Client.Avalonia.Video.Preview;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Console.Error.WriteLine($"Unhandled preview exception: {e.ExceptionObject}");
        try
        {
            // Register the bundled runtime before any GStreamer or native video calls.
            GstNativeLibraryResolver.Register();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception exception)
        {
            new ConsoleLogger().LogCritical(exception, "Video preview startup failed");
            throw;
        }
    }

    // The same rendering as the desktop app, so the video surface picks the same presenter
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .With(new X11PlatformOptions
            {
                RenderingMode = [X11RenderingMode.Egl, X11RenderingMode.Glx, X11RenderingMode.Software]
            })
            .With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software]
            })
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = 256 * 1024 * 1024 })
            .UseSkia()
            .UseReactiveUI(_ => { });
}
