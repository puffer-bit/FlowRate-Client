using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Settings;
using Client.ViewModels.Sessions.Hybrid.Events;
using Shared.Models.Media;

namespace Client.ViewModels.Sessions.Hybrid;

// The session events this part reacts to. They arrive on the UI thread, in the order set by ActiveHybridSessionVM
public sealed partial class HybridBroadcastGate :
    IEventHandler<SessionJoinedEvent>, IEventHandler<SessionMediaChangedEvent>,
    IEventHandler<VideoSettingsChangedEvent>, IEventHandler<LanguageChangedEvent>
{
    public ValueTask HandleAsync(SessionJoinedEvent evt, CancellationToken ct) =>
        _context.IsClosed ? ValueTask.CompletedTask : UpdateBlocks();

    public ValueTask HandleAsync(SessionMediaChangedEvent evt, CancellationToken ct) => UpdateBlocks();

    // An encoder or H.264 High may have been turned on or off, which changes what can be sent
    public ValueTask HandleAsync(VideoSettingsChangedEvent evt, CancellationToken ct) => UpdateBlocks();

    public ValueTask HandleAsync(LanguageChangedEvent evt, CancellationToken ct) => UpdateBlocks();
}
