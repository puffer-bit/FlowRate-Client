namespace Client.Application.Ports;

/// <summary>What the display is kept awake for; each has a preference of its own.</summary>
public enum ScreenAwakeReason
{
    Watching,
    Sharing
}

/// <summary>UI-thread leases that keep the display awake while video is watched or the screen is shared.</summary>
public interface IScreenAwakeService : IDisposable
{
    IDisposable Acquire(ScreenAwakeReason reason);
}
