using System;
using System.Collections.Generic;
using Client.ViewModels.Sessions.Chat;

namespace Client.Services;

/// <summary>What another application shared with this one.</summary>
/// <param name="Text">A text or a link; null for none.</param>
/// <param name="Files">Read from where they are when the message is sent.</param>
public sealed record SharedContent(string? Text, IReadOnlyList<PickedFile> Files)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text) && Files.Count == 0;
}

/// <summary>
/// What other applications share with this one. The host posts it from any thread, maybe before the main window
/// exists; the main window takes it once there are chats to choose from.
/// </summary>
public static class IncomingShares
{
    private static readonly object Gate = new();
    private static SharedContent? _pending;

    /// <summary>Raised on the thread of the host when something waits to be taken.</summary>
    public static event Action? Received;

    /// <summary>Only the newest one is kept: it is what the user is doing now.</summary>
    public static void Post(SharedContent content)
    {
        lock (Gate)
            _pending = content;
        Received?.Invoke();
    }

    public static bool HasPending
    {
        get
        {
            lock (Gate)
                return _pending != null;
        }
    }

    public static SharedContent? Take()
    {
        lock (Gate)
        {
            var content = _pending;
            _pending = null;
            return content;
        }
    }
}
