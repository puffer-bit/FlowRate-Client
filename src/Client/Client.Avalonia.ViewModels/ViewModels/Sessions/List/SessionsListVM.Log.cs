using Client.Core.Coordinator;
using Microsoft.Extensions.Logging;

namespace Client.ViewModels.Sessions.List;

public sealed partial class SessionsListVM
{
    [LoggerMessage(LogLevel.Error, "Failed to get the peers of hybrid session {SessionId} ({SessionName}): {Result}")]
    private partial void LogPeersRequestFailed(int sessionId, string sessionName, RequestResult result);
}
