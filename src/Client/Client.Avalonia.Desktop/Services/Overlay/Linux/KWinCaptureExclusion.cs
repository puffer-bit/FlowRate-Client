using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Tmds.DBus.Protocol;

namespace Client.Services.Overlay.Linux;

/// <summary>
/// Keeps the overlay of this process out of screenshots and screen casts on KDE Plasma 6.6 and later. An application
/// cannot ask KWin for that itself, but a script inside KWin can: it marks the overlay each time it is shown, before
/// the first frame of it, and tells us so. The script lives until this object is disposed.
/// </summary>
internal sealed partial class KWinCaptureExclusion : IPathMethodHandler, IAsyncDisposable
{
    private const string Service = "org.kde.KWin";
    private const string ScriptingPath = "/Scripting";
    private const string ScriptingInterface = "org.kde.kwin.Scripting";
    private const string ScriptInterface = "org.kde.kwin.Script";
    private const string ReportInterface = "org.flowrate.Overlay";
    private const string ScriptPrefix = "flowrate-overlay-";
    private const string ScriptExtension = ".js";

    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan HideTimeout = TimeSpan.FromSeconds(1);

    private readonly DBusConnection _connection;
    private readonly ILogger _logger;
    private readonly string _scriptPath;
    private readonly string _scriptName;
    private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The windows being shown, by their class
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _waiting = new();

    private KWinCaptureExclusion(DBusConnection connection, string directory, ILogger logger)
    {
        _connection = connection;
        _logger = logger;
        _scriptName = ScriptPrefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        _scriptPath = Path.Combine(directory, _scriptName + ScriptExtension);
    }

    /// <summary>
    /// What the class of an overlay window must start with: the script finds the windows by it. The rest tells the
    /// windows apart.
    /// </summary>
    public static string WindowClassPrefix => "flowrate-overlay-";

    /// <summary>
    /// The end of the class of a window that is made the active one when shown. KWin does not let an application do that
    /// over a game, and a game keeps the pointer until another window is active.
    /// </summary>
    public static string ActiveClassSuffix => "-interactive";

    /// <summary>The class of the window that lies under the other overlays, though it is shown after them.</summary>
    public static string LowestClass => WindowClassPrefix + "drawings";

    string IPathMethodHandler.Path => "/org/flowrate/Overlay";

    bool IPathMethodHandler.HandlesChildPaths => false;

    /// <returns>Null where the overlay cannot be kept out of the capture: another desktop or an older Plasma.</returns>
    public static async Task<KWinCaptureExclusion?> StartAsync(ILogger logger)
    {
        // Private to the user and gone with the session, as the scripts of KWin are
        if (Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is not { Length: > 0 } directory ||
            DBusAddress.Session is not { } address)
            return null;

        var exclusion = new KWinCaptureExclusion(new DBusConnection(address), directory, logger);

        try
        {
            if (await exclusion.StartAsync().WaitAsync(CallTimeout))
                return exclusion;

            exclusion.LogUnsupported();
        }
        catch (Exception exception)
        {
            exclusion.LogStartFailed(exception);
        }

        await exclusion.DisposeAsync();
        return null;
    }

    /// <summary>
    /// Waits until KWin has marked an overlay window. To be called before the window is shown, every time: KWin
    /// takes a window shown again for a new one.
    /// </summary>
    /// <returns>False when that did not happen, and the window would be seen in the capture.</returns>
    public async Task<bool> WaitHiddenAsync(string windowClass)
    {
        var hidden = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[windowClass] = hidden;

        try
        {
            return await hidden.Task.WaitAsync(HideTimeout);
        }
        catch (TimeoutException)
        {
            LogNotHidden();
            return false;
        }
        finally
        {
            // Unless the window is being shown once more already
            _waiting.TryRemove(new KeyValuePair<string, TaskCompletionSource<bool>>(windowClass, hidden));
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await UnloadAsync(_scriptName).WaitAsync(CallTimeout);
        }
        catch (Exception exception)
        {
            LogUnloadFailed(exception);
        }

        _connection.Dispose();
        DeleteScript(_scriptPath);
    }

    ValueTask IPathMethodHandler.HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;

        if (request.InterfaceAsString != ReportInterface || request.SignatureAsString != "sb")
        {
            context.ReplyUnknownMethodError();
            return default;
        }

        var reader = request.GetBodyReader();
        var windowClass = reader.ReadString();
        var value = reader.ReadBool();

        if (request.MemberAsString == "Started")
            _started.TrySetResult(value);
        else if (request.MemberAsString == "Shown" && _waiting.TryGetValue(windowClass, out var waiting))
            waiting.TrySetResult(value);

        if (!context.NoReplyExpected)
        {
            using var writer = context.CreateReplyWriter("");
            context.Reply(writer.CreateMessage());
        }

        return default;
    }

    private async Task<bool> StartAsync()
    {
        await _connection.ConnectAsync();
        _connection.AddMethodHandler(this);
        await UnloadLeftoversAsync();
        await File.WriteAllTextAsync(_scriptPath, CreateScript());

        var id = await _connection.CallMethodAsync(CreateCall(ScriptingPath, ScriptingInterface, "loadScript",
            _scriptPath, _scriptName), static (Message message, object? _) => message.GetBodyReader().ReadInt32());

        if (id < 0)
            return false;

        // Only ours: "start" of the scripting object would run every script that waits
        await _connection.CallMethodAsync(CreateCall(
            string.Create(CultureInfo.InvariantCulture, $"{ScriptingPath}/Script{id}"), ScriptInterface, "run"));

        return await _started.Task;
    }

    // A process that crashed leaves its script in KWin. The file next to it tells which one it was
    private async Task UnloadLeftoversAsync()
    {
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(_scriptPath)!, ScriptPrefix + "*" + ScriptExtension))
        {
            var name = Path.GetFileNameWithoutExtension(path);

            if (path != _scriptPath && Directory.Exists("/proc/" + name[ScriptPrefix.Length..]))
                continue;

            await UnloadAsync(name);
            DeleteScript(path);
        }
    }

    private Task<bool> UnloadAsync(string name) =>
        _connection.CallMethodAsync(CreateCall(ScriptingPath, ScriptingInterface, "unloadScript", name),
            static (Message message, object? _) => message.GetBodyReader().ReadBool());

    // The property is undefined before Plasma 6.6; setting it there would change nothing
    private string CreateScript() => $$"""
        function report(method, windowClass, value) {
            callDBus("{{_connection.UniqueName}}", "{{((IPathMethodHandler)this).Path}}", "{{ReportInterface}}", method, windowClass, value);
        }

        let interactive = null;
        let previous = null;

        function added(window) {
            const windowClass = String(window.resourceClass);

            // The desktop asks what to share: over the overlay, which would hide the question, and not under the game
            if (interactive && isPortal(window)) {
                window.keepAbove = true;
                workspace.activeWindow = window;
                return;
            }

            if (window.pid !== {{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}})
                return;

            if (windowClass.startsWith("{{WindowClassPrefix}}"))
                hide(window, windowClass);

            if (windowClass === "{{LowestClass}}")
                raiseOthers(window);

            if (windowClass.endsWith("{{ActiveClassSuffix}}")) {
                window.skipSwitcher = true;
                window.skipTaskbar = true;
                window.skipPager = true;
                window.keepAbove = true;
                interactive = window;
                previous = workspace.activeWindow;
                workspace.activeWindow = window;
            }
        }

        // KWin looks for the next window only on the monitor of the closed one, and the game may be on another
        function removed(window) {
            if (interactive && isPortal(window))
                workspace.activeWindow = interactive;

            if (window !== interactive)
                return;

            const active = workspace.activeWindow;
            if ((!active || active === window || active.desktopWindow) && workspace.windowList().includes(previous))
                workspace.activeWindow = previous;

            interactive = null;
            previous = null;
        }

        function raiseOthers(lowest) {
            for (const window of workspace.windowList()) {
                if (window !== lowest && window.pid === lowest.pid && String(window.resourceClass).startsWith("{{WindowClassPrefix}}"))
                    workspace.raiseWindow(window);
            }
        }

        function isPortal(window) {
            return String(window.resourceClass).includes("portal");
        }

        function hide(window, windowClass) {
            window.excludeFromCapture = true;
            report("Shown", windowClass, window.excludeFromCapture === true);
        }

        workspace.windowAdded.connect(added);
        workspace.windowRemoved.connect(removed);
        const windows = workspace.windowList();
        windows.forEach(added);
        report("Started", "", windows.length > 0 && windows[0].excludeFromCapture !== undefined);
        """;

    private MessageBuffer CreateCall(string path, string @interface, string method, params ReadOnlySpan<string> arguments)
    {
        using var writer = _connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, path, @interface, method,
            arguments.Length == 0 ? null : new string('s', arguments.Length));

        foreach (var argument in arguments)
            writer.WriteString(argument);

        return writer.CreateMessage();
    }

    private void DeleteScript(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogDeleteFailed(exception, path);
        }
    }

    [LoggerMessage(LogLevel.Information, "KWin cannot keep a window out of the capture, Plasma 6.6 or later is needed")]
    private partial void LogUnsupported();

    [LoggerMessage(LogLevel.Warning, "Could not start the KWin script that keeps the overlay out of the capture")]
    private partial void LogStartFailed(Exception exception);

    [LoggerMessage(LogLevel.Warning, "KWin did not keep the overlay out of the capture, so it is not shown")]
    private partial void LogNotHidden();

    [LoggerMessage(LogLevel.Warning, "Could not unload the KWin script of the overlay")]
    private partial void LogUnloadFailed(Exception exception);

    [LoggerMessage(LogLevel.Warning, "Could not delete the KWin script {Path}")]
    private partial void LogDeleteFailed(Exception exception, string path);
}
