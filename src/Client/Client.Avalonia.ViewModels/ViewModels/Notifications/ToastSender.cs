namespace Client.ViewModels.Notifications;

/// <summary>The person a notification is from, for a view that shows it as their words.</summary>
/// <param name="Text">What goes under the name: the title of the notification would only repeat it.</param>
public sealed record ToastSender(string Name, string? AvatarUrl, string Text);
