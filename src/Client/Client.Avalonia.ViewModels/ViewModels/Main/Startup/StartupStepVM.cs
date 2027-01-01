using System.Threading.Tasks;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Main;

/// <summary>
/// One thing the user is asked or told on the startup screen before the application loads. A new step is a class
/// of its own in the list of <see cref="StartupStepsVM"/>, with a template in StartupStatus.axaml.
/// </summary>
public abstract class StartupStepVM : ReactiveObject
{
    private readonly TaskCompletionSource _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The user has answered, and the step fades out.</summary>
    public bool IsLeaving
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> ContinueCommand { get; }

    /// <summary>Whether to show the step at this start.</summary>
    public abstract bool IsNeeded { get; }

    protected StartupStepVM()
    {
        ContinueCommand = ReactiveCommand.Create(Continue);
    }

    /// <summary>Remembers the answer for the next starts.</summary>
    public abstract Task SaveAsync();

    internal async Task WaitForAnswerAsync()
    {
        await _answer.Task;
        IsLeaving = true;
    }

    private void Continue() => _answer.TrySetResult();
}
