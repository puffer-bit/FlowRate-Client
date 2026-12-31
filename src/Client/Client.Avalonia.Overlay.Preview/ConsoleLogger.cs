using System;
using Microsoft.Extensions.Logging;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>Prints what the video surface reports, so a failed fast path shows in the terminal.</summary>
internal class ConsoleLogger : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        var output = logLevel >= LogLevel.Warning ? Console.Error : Console.Out;
        output.WriteLine($"[{DateTimeOffset.Now:O}] [{logLevel}] {formatter(state, exception)}");

        if (exception != null)
            output.WriteLine(exception);
    }
}

internal sealed class ConsoleLogger<T> : ConsoleLogger, ILogger<T>;
