using System;
using Microsoft.Extensions.Logging;

namespace Client.ViewModels.Main;

public sealed partial class MainWindowVM
{
    [LoggerMessage(LogLevel.Warning, "[{Coordinator}] Failed to remember the successful connection")]
    private partial void LogSuccessfulConnectionSaveFailed(Exception exception, string coordinator);

    [LoggerMessage(LogLevel.Warning, "What this device kept of the deleted account of {Coordinator} was not removed")]
    private partial void LogDeletedAccountCleanupFailed(Exception exception, string coordinator);

    [LoggerMessage(LogLevel.Error, "[{Coordinator}] Failed to retrieve the sessions info")]
    private partial void LogSessionsInfoFailed(Exception exception, string coordinator);

    [LoggerMessage(LogLevel.Debug, "[{Coordinator}] Loading the sessions info stopped: the connection is gone")]
    private partial void LogSessionsLoadInterrupted(Exception exception, string coordinator);

    [LoggerMessage(LogLevel.Information, "{Line}")]
    private partial void LogChatOpen(string line);
}
