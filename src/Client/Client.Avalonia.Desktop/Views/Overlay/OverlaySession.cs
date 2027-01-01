using System.Collections.Generic;
using System.Collections.ObjectModel;
using Client.Core.Settings;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Notifications;
using Client.ViewModels.Sessions.Hybrid;
using Client.ViewModels.Sessions.List;
using ReactiveUI;

namespace Client.Views.Overlay;

/// <summary>What the overlay shows and controls, in the view models of the client.</summary>
/// <param name="Members">Everybody in the session, us included.</param>
/// <param name="Bar">Our side of the session.</param>
/// <param name="Notices">Each with its <see cref="ToastVM.Sender"/>.</param>
/// <param name="Questions">The questions of the session and of the client. The clickable overlay asks them while it is open.</param>
/// <param name="SelectSources">The choice of what to share, answered the same way.</param>
internal sealed record OverlaySession(
    IEnumerable<PeerVM> Members,
    HybridSessionStatusBarVM Bar,
    ObservableCollection<ToastVM> Notices,
    IReadOnlyList<Interaction<MessageBoxVM, Result>> Questions,
    Interaction<VideoSourceSelectWindowVM, ScreenShareRequest?> SelectSources);

/// <summary>What the user chooses about the overlay.</summary>
/// <param name="Scale">1 is the usual size. The marks and the lines of the viewers keep theirs: they show a place.</param>
/// <param name="Keys">The keys that open and close the clickable overlay, as they are named to the user. Null without any.</param>
internal sealed record OverlayLook(OverlayCorner MembersCorner, OverlayCorner NoticesCorner, double Scale, string? Keys);
