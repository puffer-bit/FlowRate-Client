using Client.Avalonia.Localization;
using Client.Core.Push;

namespace Client.Services;

/// <summary>The line a notification shows for a message.</summary>
public static class MessagePreview
{
    public static string Of(PushPayload message)
    {
        if (!string.IsNullOrEmpty(message.Text))
            return message.Text;

        return message.Attachment switch
        {
            PushAttachmentKind.Image => Strings.Get("push.attachment.image"),
            PushAttachmentKind.Video => Strings.Get("push.attachment.video"),
            PushAttachmentKind.File => Strings.Get("push.attachment.file"),
            _ => Strings.Get("chat.attachment")
        };
    }
}
