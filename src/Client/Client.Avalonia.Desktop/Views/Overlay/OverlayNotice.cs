using Client.ViewModels.Notifications;

namespace Client.Views.Overlay;

/// <summary>A notification of the overlay: the one of the client and who it is from.</summary>
internal sealed record OverlayNotice(ToastVM Toast, string UserName, string? AvatarUrl);
