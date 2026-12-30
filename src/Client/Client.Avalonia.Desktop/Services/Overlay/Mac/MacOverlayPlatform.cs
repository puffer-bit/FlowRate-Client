using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform;

namespace Client.Services.Overlay.Mac;

/// <summary>The overlay in windows of AppKit, over the menu bar and the fullscreen spaces of other applications.</summary>
/// <param name="hides">False leaves the windows in the capture.</param>
internal sealed partial class MacOverlayPlatform(bool hides) : IOverlayPlatform
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    // Over the menu bar (24), the Dock and the menus of other applications (101)
    private const nint LowestLevel = 102;

    // On every space, still while the spaces slide, never in the window cycle, over fullscreen applications
    private const nint EverySpace = 1 << 0 | 1 << 4 | 1 << 6 | 1 << 8;

    private const nint PolicyRegular = 0;
    private const nint PolicyAccessory = 1;

    private const nint SharingNone = 0;
    private const nint AnimationNone = 2;
    private const nint ActivateIgnoringOthers = 1 << 1;

    public bool CanHideFromCapture => hides;

    // Only an application without an icon in the Dock may have windows over the fullscreen of another one. What counts is
    // the moment the window is created: it keeps the right when the application is an ordinary one again
    public IDisposable BeginCreation() => new Creation();

    public void Prepare(Window window, OverlayRole role)
    {
        Apply(window, role);

        // Avalonia sets the level and the spaces of its own when it shows the window, and at that level macOS squeezes it
        // under the menu bar. So the place it was given is given again
        var position = window.Position;
        var height = window.Height;
        window.PositionChanged += (_, e) =>
        {
            if (!window.IsVisible)
                position = e.Point;
        };
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Layoutable.HeightProperty && !window.IsVisible)
                height = window.Height;
        };
        window.Opened += (_, _) =>
        {
            Apply(window, role);
            window.Height = height;
            window.Position = position;
        };

        if (role == OverlayRole.Interactive)
            GiveFocusWhileShown(window);
    }

    // The level is enough. The fullscreen of macOS is a space of its own, and the game would slide away
    public void MakeFullscreen(Window window)
    {
    }

    public Task<bool> HideFromCaptureAsync(OverlayRole role, Window window)
    {
        if (!hides)
            return Task.FromResult(false);

        var handle = HandleOf(window);
        Send(handle, Selector("setSharingType:"), SharingNone);
        return Task.FromResult(Send(handle, Selector("sharingType")) == SharingNone);
    }

    // macOS does not tell. The pointer is given back by a game that is no longer active
    public bool IsPointerHeld(Window window) => false;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static void Apply(Window window, OverlayRole role)
    {
        var handle = HandleOf(window);
        Send(handle, Selector("setLevel:"), LowestLevel + (int)role);
        Send(handle, Selector("setCollectionBehavior:"), EverySpace);
        Send(handle, Selector("setAnimationBehavior:"), AnimationNone);
        Send(handle, Selector("setHasShadow:"), 0);
        // Hidden with the application otherwise
        Send(handle, Selector("setCanHide:"), 0);
        // Left alone, a transparent window takes the clicks wherever something is drawn
        Send(handle, Selector("setIgnoresMouseEvents:"), role == OverlayRole.Interactive ? 0 : 1);
    }

    private static void GiveFocusWhileShown(Window window)
    {
        nint previous = 0;

        window.Opened += (_, _) =>
        {
            var front = Send(Send(Class("NSWorkspace"), Selector("sharedWorkspace")), Selector("frontmostApplication"));
            var own = Send(Class("NSRunningApplication"), Selector("currentApplication"));
            if (front != 0 && Send(front, Selector("processIdentifier")) != Send(own, Selector("processIdentifier")))
                previous = Send(front, Selector("retain"));

            Send(Send(Class("NSApplication"), Selector("sharedApplication")), Selector("activateIgnoringOtherApps:"), 1);
            Send(HandleOf(window), Selector("makeKeyAndOrderFront:"), 0);
        };
        window.Closing += (_, _) =>
        {
            if (previous == 0)
                return;

            // Not when the user has switched to something else already
            var application = Send(Class("NSApplication"), Selector("sharedApplication"));
            if ((Send(application, Selector("isActive")) & 0xFF) != 0)
                Send(previous, Selector("activateWithOptions:"), ActivateIgnoringOthers);
            Send(previous, Selector("release"));
            previous = 0;
        };
    }

    private static nint HandleOf(Window window) =>
        window.TryGetPlatformHandle() is IMacOSTopLevelPlatformHandle { NSWindow: not 0 } handle
            ? handle.NSWindow
            : throw new InvalidOperationException("The overlay has no window of macOS.");

    private static nint Class(string name) => objc_getClass(name);

    private static nint Selector(string name) => sel_registerName(name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector, nint argument);

    private sealed class Creation : IDisposable
    {
        public Creation() => SetPolicy(PolicyAccessory);

        public void Dispose() => SetPolicy(PolicyRegular);

        private static void SetPolicy(nint policy) =>
            Send(Send(Class("NSApplication"), Selector("sharedApplication")), Selector("setActivationPolicy:"), policy);
    }
}
