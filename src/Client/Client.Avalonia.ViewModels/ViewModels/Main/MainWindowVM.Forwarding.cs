using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Avalonia.Localization;
using Client.Services;
using Client.ViewModels.Sessions.Forward;

namespace Client.ViewModels.Main;

// Forwarding a message from an opened chat to others
public sealed partial class MainWindowVM
{
    private bool _isForwarding;

    private async Task ForwardMessage(ForwardSource source)
    {
        if (_coordinatorSession is not { } session || _isForwarding)
            return;

        _isForwarding = true;
        try
        {
            using var vm = new ForwardMessageVM(session, source,
                ForwardTargets.Find(session, source.Message.Images.Count + source.Message.Files.Count > 0,
                    SessionsList.PrivateChats, SessionsList.Channels));
            await ShowForwardWindow.Handle(vm);

            // The user stays in the chat they forwarded from, so the notice is all that tells
            if (vm.Sent.Count > 0)
                _notifications.Show(NotificationType.Success, vm.Sent.Count == 1
                    ? Strings.Format("forward.sent.one", ("name", vm.Sent[0].Name))
                    : Strings.Format("forward.sent.many", ("count", vm.Sent.Count)));
        }
        finally
        {
            _isForwarding = false;
        }
    }
}
