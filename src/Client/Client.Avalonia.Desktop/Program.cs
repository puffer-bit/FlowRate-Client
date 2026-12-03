using Avalonia;
using System;
using Client.Core.Media;
using Client.Avalonia.Icons;
using Client.GStreamer;
using Client.GStreamer.Loader;
using Client.Platform;
using Client.Tools.AppInfo;
using Client.Services.Logging;
using Client.Tools.Logging;
using ReactiveUI.Avalonia;
using Serilog;
using SkiaSharp;
using Velopack;

namespace Client;

sealed class Program
{
    internal static Client.Services.SingleInstance? Instance { get; private set; }

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Before any native library starts its threads
        NativeMemory.LimitArenas();

        AppRestart.WaitForPreviousProcess();

        // First of all: the installer and the updater start the application to run its hooks, and it
        // exits right after them. A downloaded update the user did not restart into is applied here too.
        // On Windows they also point flowrate:// links at the installed copy
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows())
            velopack = velopack
                .OnAfterInstallFastCallback(_ => Client.Services.WindowsLinkScheme.Register())
                .OnAfterUpdateFastCallback(_ => Client.Services.WindowsLinkScheme.Register())
                .OnBeforeUninstallFastCallback(_ => Client.Services.WindowsLinkScheme.Unregister());
        velopack.Run();

        try
        {
            LaunchOptions.Configure(args);
            if (LaunchOptions.Current.Help || LaunchOptions.Current.Version)
            {
                Client.Services.LaunchConsole.Attach();
                Console.WriteLine(LaunchOptions.Current.Help ? LaunchOptions.HelpText : AppInformation.GetClientBuildVersion());
                return;
            }
            AppDirectories.ConfigureFromArguments(args);
        }
        catch (Exception e) when (e is ArgumentException or System.IO.IOException or UnauthorizedAccessException
                                  or NotSupportedException or System.Security.SecurityException)
        {
            Client.Services.LaunchConsole.Attach();
            Console.Error.WriteLine($"Cannot start FlowRate: {e.Message}");
            Environment.ExitCode = 1;
            return;
        }

        using var instance = new Client.Services.SingleInstance(LaunchOptions.Current.AllowMultipleInstances);
        if (!instance.IsPrimary)
        {
            try
            {
                if (!instance.RequestLaunchAsync(LaunchOptions.Current.Link).GetAwaiter().GetResult())
                    return;
            }
            catch (Exception e) when (e is System.IO.IOException or OperationCanceledException
                                      or UnauthorizedAccessException or TimeoutException)
            {
                Client.Services.LaunchConsole.Attach();
                Console.Error.WriteLine($"Cannot activate FlowRate: {e.Message}");
                Environment.ExitCode = 1;
                return;
            }
        }
        Instance = instance;

        // Opened once the main window is up, which takes it before connecting anywhere
        Client.Services.IncomingLinks.Post(LaunchOptions.Current.Link);

        // Before Avalonia, so that a crash at any point of the start is written to the log files too
        Log.Logger = ClientLogging.CreateSerilogLogger(new LoggingOptions
        {
            WriteToFiles = !LaunchOptions.Current.NoFileLogging,
            MinimumLevel = LaunchOptions.Current.LogLevel ?? new LoggingOptions().MinimumLevel
        });
        ClientLogging.LogUnhandledExceptions();
        ClientLogging.LogStartup(AppInformation.GetClientBuildVersion());
        RegisterLinkScheme();

        try
        {
            HardwareAcceleration.Load();
            if (!HardwareAcceleration.IsEnabled)
                Log.Information("Hardware acceleration is off ({Reason}): software rendering and video codecs",
                    HardwareAcceleration.IsForcedOff ? "--software-rendering" : "settings");
            GStreamerSettings.AllowHardwareCodecs = HardwareAcceleration.IsEnabled;
            GStreamerSettings.CacheDirectory = System.IO.Path.Combine(AppDirectories.Data, "gstreamer");
            MediaRuntime.Configure(LaunchOptions.Current.DisableMedia ? ["--no-media"] : []);
            if (!MediaRuntime.IsEnabled)
            {
                Log.Information("Media disabled by launch options; OpenAL interface sounds remain available");
            }
            if (MediaRuntime.IsEnabled)
                GstNativeLibraryResolver.Register();
            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e)
        {
            Log.Fatal(e, "The application crashed");
            throw;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    /// <summary>
    /// Points flowrate:// links at this client on every start, so that running it once is enough. The installer and
    /// flowrate-linux.sh do it too; macOS takes the scheme from Info.plist and Android from the manifest. Development
    /// builds leave the links to the installed client.
    /// </summary>
    private static void RegisterLinkScheme()
    {
#if !DEBUG
        System.Threading.Tasks.Task.Run(() =>
        {
            if (OperatingSystem.IsWindows())
                Client.Services.WindowsLinkScheme.Register();
            else if (OperatingSystem.IsLinux())
                Client.Services.LinuxLinkScheme.Register();
        });
#endif
    }

    internal static void RestartWithoutMedia() => AppRestart.WithoutMedia();

    /// <summary>Starts a new process with the same arguments and closes this one the usual way.</summary>
    internal static void Restart()
    {
        AppRestart.StartNewProcess();
        (global::Avalonia.Application.Current?.ApplicationLifetime as
            global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithAppFonts()
            .LogToJournal()
            // The main window draws its own title bar; on X11 that needs the frame drawn by Avalonia too.
            // Avalonia 12.1 marks the option experimental
#pragma warning disable AVALONIA_X11_CSD
            .With(new X11PlatformOptions
            {
                EnableDrawnDecorations = true,
                // EGL first: only an EGL context imports the DMA-BUF frames of hardware decoders, see
                // VideoSurfaceProbe. GLX and the framebuffer remain where EGL does not start
                RenderingMode = !HardwareAcceleration.IsEnabled ? [X11RenderingMode.Software]
                    : [X11RenderingMode.Egl, X11RenderingMode.Glx, X11RenderingMode.Software]
            })
#pragma warning restore AVALONIA_X11_CSD
            // ANGLE on Direct3D 11 is the only Windows renderer that shares GL contexts and imports
            // D3D11 frames, see VideoSurfaceProbe
            .With(new Win32PlatformOptions
            {
                RenderingMode = !HardwareAcceleration.IsEnabled ? [Win32RenderingMode.Software]
                    : [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software]
            })
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = 64 * 1024 * 1024 })
            .UseSkia()
            // The pictures Skia scales on the processor; the default is 32 MB
            .AfterSetup(_ => SKGraphics.SetResourceCacheTotalByteLimit(16 * 1024 * 1024))
            .UseReactiveUI(_ => { })
#if DEBUG
            .WithDeveloperTools()
#endif
            ;
}
