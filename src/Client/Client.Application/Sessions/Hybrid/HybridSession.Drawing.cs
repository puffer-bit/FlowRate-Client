using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Shared.Protocol;
using Shared.Validation;

namespace Client.Application.Sessions.Hybrid;

/// <summary>Drawing of the viewers on a shared screen: on ours, and ours on those of the others.</summary>
public sealed partial class HybridSession
{
    private sealed record ScreenDrawingState(bool IsAllowed, IReadOnlyCollection<int> ForbiddenUserIds);

    // Replaced whole: a start of the share reads it on its own thread
    private volatile ScreenDrawingState _screenDrawing = new(false, []);

    public bool CanDrawOnScreens => HasServerFeature(ServerFeatures.ScreenDrawing);

    public Task<RequestResult> SetScreenDrawingAsync(bool isAllowed, IReadOnlyCollection<int> forbiddenUserIds)
    {
        _screenDrawing = new ScreenDrawingState(isAllowed, forbiddenUserIds.Take(Limits.ScreenDrawingForbiddenMaxCount).ToArray());
        // Without a share the next start sends it
        return _screenOutbound == null ? Task.FromResult(RequestResult.Success) : SendScreenDrawingAsync();
    }

    public void DrawOnScreen(int sharerUserId, ScreenStrokePart part)
    {
        if (CanDrawOnScreens)
            _coordinatorSession.DrawInHybridSession(Model.Id, sharerUserId, part);
    }

    private async Task<RequestResult> SendScreenDrawingAsync()
    {
        if (!CanDrawOnScreens)
            return RequestResult.Success;

        var (isAllowed, forbiddenUserIds) = _screenDrawing;
        return await _coordinatorSession.SetScreenDrawingInHybridSession(Model.Id, isAllowed, forbiddenUserIds);
    }
}
