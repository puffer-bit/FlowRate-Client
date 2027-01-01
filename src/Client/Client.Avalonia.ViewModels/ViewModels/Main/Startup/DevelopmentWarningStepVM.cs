using System.Threading.Tasks;
using Client.Application.Settings;

namespace Client.ViewModels.Main;

/// <summary>The application is still in development; told at every start until the user hides it.</summary>
public sealed class DevelopmentWarningStepVM(StartupMarks marks, StartupOptions options) : StartupStepVM
{
    private const string MarkName = "development-warning-dismissed";

    public bool DoNotShowAgain { get; set; }

    public override bool IsNeeded => options.ShowsDevelopmentWarning && !marks.Exists(MarkName);

    public override Task SaveAsync() => DoNotShowAgain ? marks.SaveAsync(MarkName, "dismissed") : Task.CompletedTask;
}
