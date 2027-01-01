namespace Client.Core;

/// <summary>Host mode and platform capabilities for this process.</summary>
public static class ApplicationRuntime
{
    public static bool IsBrowser { get; private set; }
    public static bool SupportsUpdates => !IsBrowser;
    /// <summary>Screens, cameras and the media of chats, over GStreamer and the native libwebrtc.</summary>
    public static bool SupportsMedia => !IsBrowser;

    /// <summary>
    /// The voice of hybrid sessions and calls: everywhere, the browser included, which has a peer connection
    /// of its own. Wider than <see cref="SupportsMedia"/>.
    /// </summary>
    public static bool SupportsVoice => true;

    /// <summary>
    /// Watching the streams of others, and the presentation and transfer of the video settings: everywhere,
    /// the browser included, which decodes by itself. Wider than <see cref="SupportsMedia"/>.
    /// </summary>
    public static bool SupportsVideoWatching => true;
    public static bool SupportsTray => !IsBrowser;

    /// <summary>
    /// Streams of hybrid sessions in windows of their own, picture in picture among them, and paused while nobody
    /// sees them: the desktop, where they are decoded by the client itself.
    /// </summary>
    public static bool SupportsStreamWindows => SupportsMedia && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();

    /// <summary>Whether our own screen can be shared: the phone sends its camera alone.</summary>
    public static bool SupportsScreenSharing => SupportsMedia && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();

    /// <summary>The overlay over the other applications, in windows only a desktop has.</summary>
    public static bool SupportsOverlay => !IsBrowser && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();
    public static bool SupportsCustomTitleBar => !IsBrowser;
    public static bool SupportsGlobalHotKeys => !IsBrowser;

    /// <summary>The browser host supplies --browser internally; desktop cannot enable it.</summary>
    public static void Configure(IEnumerable<string> arguments)
    {
        var isBrowser = arguments.Contains("--browser");
        if (isBrowser && !OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("Browser mode is only available in the browser host.");

        IsBrowser = isBrowser;
    }
}
