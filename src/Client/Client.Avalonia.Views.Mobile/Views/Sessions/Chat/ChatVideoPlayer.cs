using Client.Mobile.Views.Common.Media;
using Client.Services;
using Client.Views.Shared.Common;

namespace Client.Mobile.Views.Sessions.Chat;

/// <summary>The video player of a message on a phone: drawn by <see cref="PictureView"/>, in a card of one width.</summary>
public sealed class ChatVideoPlayer : Client.Views.Shared.Chat.ChatVideoPlayer
{
    public ChatVideoPlayer() : this(ViewServices.Get<IChatVideoSession>(), new PictureView { ClipToBounds = true }) { }

    private ChatVideoPlayer(IChatVideoSession? session, PictureView surface)
        : base(session, surface, surface.PushFrame, surface.Clear)
    {
        FixedMaxWidth = 320;
    }
}
