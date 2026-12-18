namespace Client.Core.Media;

/// <summary>Process-wide media mode, configured by the host before creating services.</summary>
public static class MediaRuntime
{
    private static bool _isEnabled = true;
    /// <summary>All of the media: screens, cameras and the media of chats, the voice with them.</summary>
    public static bool IsEnabled => ApplicationRuntime.SupportsMedia && _isEnabled;

    /// <summary>
    /// The voice of hybrid sessions and calls, which the browser has without the rest of the media.
    /// --no-media turns it off too.
    /// </summary>
    public static bool IsVoiceEnabled => ApplicationRuntime.SupportsVoice && _isEnabled;

    /// <summary>Watching the streams of others, which the browser has without the rest of the media.</summary>
    public static bool IsVideoWatchEnabled => ApplicationRuntime.SupportsVideoWatching && _isEnabled;

    public static void Configure(IEnumerable<string> arguments) => _isEnabled = !arguments.Contains("--no-media");
}
