using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;
using Client.ViewModels.Sessions.Hybrid.Events;

namespace Client.ViewModels.Sessions.Hybrid;

// The session events this part reacts to. They arrive on the UI thread, in the order set by ActiveHybridSessionVM
public sealed partial class HybridDrawingVM :
    IEventHandler<SessionJoinedEvent>, IEventHandler<SessionUsersLoadedEvent>, IEventHandler<AudienceChangedEvent>,
    IEventHandler<LanguageChangedEvent>
{
    // Screens shared before we came are only known from the peers
    public ValueTask HandleAsync(SessionJoinedEvent evt, CancellationToken ct)
    {
        if (_context.IsClosed)
            return ValueTask.CompletedTask;

        _access.LoadSnapshot(_connection.Participants);
        UpdateAccess();
        return ValueTask.CompletedTask;
    }

    // Our name has come
    public ValueTask HandleAsync(SessionUsersLoadedEvent evt, CancellationToken ct)
    {
        UpdateAccess();
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(AudienceChangedEvent evt, CancellationToken ct)
    {
        _access.Apply(evt.Event);
        UpdateAccess();
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(LanguageChangedEvent evt, CancellationToken ct)
    {
        foreach (var screen in _screens.Values)
            screen.UpdateTexts();
        return ValueTask.CompletedTask;
    }
}
