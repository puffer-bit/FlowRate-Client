using Client.Avalonia.Video;
using Client.Services;
using Client.Views.Shared.Common;

namespace Client.Views.Sessions.Chat;

/// <summary>The video player of a message on a desktop: drawn by <see cref="VideoView"/>, opened in a window.</summary>
public sealed class ChatVideoPlayer : Client.Views.Shared.Chat.ChatVideoPlayer
{
    public ChatVideoPlayer() : this(ViewServices.Get<IChatVideoSession>(), new VideoView()) { }

    private ChatVideoPlayer(IChatVideoSession? session, VideoView surface)
        : base(session, surface, surface.PushFrame, surface.Clear)
    {
        HasFullscreen = true;
    }
}
