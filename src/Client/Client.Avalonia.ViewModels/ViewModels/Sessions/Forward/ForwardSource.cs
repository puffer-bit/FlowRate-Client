using System.Linq;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using Client.ViewModels.Sessions.Chat;

namespace Client.ViewModels.Sessions.Forward;

/// <summary>A message to forward, as the window quotes it.</summary>
/// <param name="Author">Who wrote it first.</param>
/// <param name="Summary">Its text on one line, or what it is without one.</param>
public sealed record ForwardSource(ChatMessageModel Message, string Author, string Summary)
{
    public static ForwardSource From(ChatMessageVM message) => new(message.Message,
        (message.IsForwarded ? message.ForwardedFromName : message.SenderName) ?? Strings.Get("chat.unknownUser"),
        SummaryOf(message));

    /// <summary>The text of a message on one line, or what it is without one.</summary>
    public static string SummaryOf(ChatMessageVM message)
    {
        if (message.Body is { } body && ChatMarkdown.Render(body).Text.ReplaceLineEndings(" ").Trim() is { Length: > 0 } text)
            return text;

        var model = message.Message;
        if (model.Images.Count > 0)
            return Strings.Get("privateChats.photo");
        return model.Files.FirstOrDefault() is { } file ? file.FileName : Strings.Get("privateChats.message");
    }
}
