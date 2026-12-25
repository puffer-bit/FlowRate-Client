using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Serilog;

namespace Client.Views.Shared;

/// <summary>
/// Runs the async part of an event handler. The work starts at once, so whatever it does before its first await
/// still happens inside the handler. A failure later on is logged instead of reaching the dispatcher and taking
/// the app down.
/// </summary>
public static class UiTask
{
    public static async void Run(Func<Task> work, [CallerMemberName] string caller = "")
    {
        try
        {
            await work();
        }
        catch (Exception exception)
        {
            Log.Error(exception, "The handler {Caller} failed", caller);
        }
    }
}
