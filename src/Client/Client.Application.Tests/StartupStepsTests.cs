using Client.Application.Settings;
using Client.ViewModels.Main;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Client.Application.Tests;

public sealed class StartupStepsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"flowrate-startup-{Guid.NewGuid():N}");
    private readonly StartupMarks _marks;

    public StartupStepsTests() => _marks = new StartupMarks(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    [Fact]
    public Task NeededStepsAreShownInOrder() => TestUiThread.RunAsync(async () =>
    {
        TestStep first = new(), hidden = new() { Needed = false }, last = new();
        var steps = Create(first, hidden, last);
        var shownWindows = 0;

        var run = steps.RunAsync(() => shownWindows++);
        await WaitForAsync(() => steps.Current == first);
        Assert.False(first.IsSaved);

        Answer(first);
        await WaitForAsync(() => steps.Current == last);
        Assert.True(first.IsSaved);
        Assert.False(run.IsCompleted);

        Answer(last);
        await run;
        Assert.Null(steps.Current);
        Assert.Equal(1, shownWindows);
        Assert.False(hidden.IsSaved);
    });

    [Fact]
    public Task WindowIsNotShownEarlyWithoutSteps() => TestUiThread.RunAsync(async () =>
    {
        var isShown = false;
        await Create(new TestStep { Needed = false }).RunAsync(() => isShown = true);
        Assert.False(isShown);
    });

    [Fact]
    public Task FailedSaveDoesNotStopTheStart() => TestUiThread.RunAsync(async () =>
    {
        var step = new TestStep { SaveError = new IOException("full") };
        var steps = Create(step);
        var run = steps.RunAsync(() => { });
        await WaitForAsync(() => steps.Current == step);
        Answer(step);
        await run;
        Assert.Null(steps.Current);
    });

    [Fact]
    public async Task DevelopmentWarningStaysUntilHidden()
    {
        var warning = new DevelopmentWarningStepVM(_marks, new StartupOptions());
        await warning.SaveAsync();
        Assert.True(new DevelopmentWarningStepVM(_marks, new StartupOptions()).IsNeeded);

        warning.DoNotShowAgain = true;
        await warning.SaveAsync();
        Assert.False(new DevelopmentWarningStepVM(_marks, new StartupOptions()).IsNeeded);
    }

    [Fact]
    public void DevelopmentWarningHiddenByAnOlderVersionStaysHidden()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "development-warning-dismissed"), "dismissed");
        Assert.False(new DevelopmentWarningStepVM(_marks, new StartupOptions()).IsNeeded);
    }

    [Fact]
    public void DevelopmentWarningIsNotShownInAStoreInstall() =>
        Assert.False(new DevelopmentWarningStepVM(_marks, new StartupOptions(ShowsDevelopmentWarning: false)).IsNeeded);

    [Fact]
    public async Task AcceptedTermsAreNotAskedAgain()
    {
        var terms = new TermsStepVM(_marks);
        Assert.True(terms.IsNeeded);
        await terms.SaveAsync();
        Assert.False(new TermsStepVM(_marks).IsNeeded);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("")]
    [InlineData("damaged")]
    public async Task OlderOrUnreadableAnswerAsksForTheTermsAgain(string saved)
    {
        await _marks.SaveAsync("terms-accepted", saved);
        Assert.True(new TermsStepVM(_marks).IsNeeded);
    }

    private static StartupStepsVM Create(params StartupStepVM[] steps) => new(steps, NullLogger<StartupStepsVM>.Instance);

    private static void Answer(StartupStepVM step) => ((System.Windows.Input.ICommand)step.ContinueCommand).Execute(null);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }

    private sealed class TestStep : StartupStepVM
    {
        public bool Needed { get; init; } = true;
        public Exception? SaveError { get; init; }
        public bool IsSaved { get; private set; }

        public override bool IsNeeded => Needed;

        public override Task SaveAsync()
        {
            if (SaveError != null)
                throw SaveError;
            IsSaved = true;
            return Task.CompletedTask;
        }
    }
}
