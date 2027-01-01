namespace Client.Core.Settings;

/// <summary>The corner of the monitor a list of the overlay is in. The values are saved, so they are never reused.</summary>
public enum OverlayCorner
{
    TopLeft = 0,
    TopRight = 1,
    BottomLeft = 2,
    BottomRight = 3
}

/// <summary>User preferences of the Overlay tab: what of the session is shown over the other applications.</summary>
public sealed record OverlaySettings
{
    public const double MinScale = 0.5;
    public const double MaxScale = 1.5;

    /// <summary>The overlay as a whole. Off until the user asks for it.</summary>
    public bool IsEnabled { get; init; }

    public bool ShowsMembers { get; init; } = true;

    public OverlayCorner MembersCorner { get; init; } = OverlayCorner.TopLeft;

    public bool ShowsNotifications { get; init; } = true;

    public OverlayCorner NotificationsCorner { get; init; } = OverlayCorner.BottomRight;

    /// <summary>1 is the usual size.</summary>
    public double Scale
    {
        get;
        init => field = Math.Clamp(value, MinScale, MaxScale);
    } = 1;
}
