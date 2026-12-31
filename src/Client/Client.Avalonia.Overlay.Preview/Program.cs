using System;
using System.Linq;
using Avalonia;
using Client.GStreamer.Loader;
using ReactiveUI.Avalonia;

namespace Client.Avalonia.Overlay.Preview;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var isSoftware = args.Contains("--software-rendering");

        // Before any call into GStreamer
        GstNativeLibraryResolver.Register();

        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            // The same renderers as in the desktop app
            .With(new X11PlatformOptions
            {
                RenderingMode = isSoftware ? [X11RenderingMode.Software]
                    : [X11RenderingMode.Egl, X11RenderingMode.Glx, X11RenderingMode.Software]
            })
            .UseReactiveUI(_ => { })
            .StartWithClassicDesktopLifetime(args);
    }
}
