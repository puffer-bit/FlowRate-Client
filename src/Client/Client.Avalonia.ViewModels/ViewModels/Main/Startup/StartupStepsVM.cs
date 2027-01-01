using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Avalonia.Styles.Animation;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Client.ViewModels.Main;

/// <summary>
/// What the startup screen goes through before the application loads, in the order of the list. Nothing is opened
/// and nothing connects until the last step is answered.
/// </summary>
public sealed class StartupStepsVM(IReadOnlyList<StartupStepVM> steps, ILogger<StartupStepsVM> logger) : ReactiveObject
{
    /// <summary>The step on the screen; null while there is none, and the screen shows the loading.</summary>
    public StartupStepVM? Current
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <param name="showWindow">Called before the first step: the desktop keeps its window hidden until then.</param>
    public async Task RunAsync(Action showWindow)
    {
        var needed = steps.Where(step => step.IsNeeded).ToList();
        if (needed.Count == 0)
            return;

        showWindow();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

        foreach (var step in needed)
        {
            Current = step;
            await step.WaitForAnswerAsync();
            await Task.Delay(Motion.Get(MotionDuration.Medium));
            await SaveAsync(step);
        }

        Current = null;
    }

    private async Task SaveAsync(StartupStepVM step)
    {
        try
        {
            await step.SaveAsync();
        }
        catch (Exception exception)
        {
            // Not a reason to stop the start: the user is asked again next time
            logger.LogWarning(exception, "Could not save the answer to {Step}", step.GetType().Name);
        }
    }
}
