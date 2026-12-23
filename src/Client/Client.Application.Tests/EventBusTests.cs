using Client.Application.Events;
using Xunit;

namespace Client.Application.Tests;

public sealed class EventBusTests
{
    private record Joined(int UserId);
    private record Left(int UserId);
    private record Kicked(int UserId) : Left(UserId);

    private sealed class Recorder(string name, List<string> log) : IEventHandler<Joined>, IEventHandler<Left>
    {
        public ValueTask HandleAsync(Joined evt, CancellationToken ct)
        {
            log.Add($"{name}:joined:{evt.UserId}");
            return ValueTask.CompletedTask;
        }

        public ValueTask HandleAsync(Left evt, CancellationToken ct)
        {
            log.Add($"{name}:{evt.GetType().Name.ToLowerInvariant()}:{evt.UserId}");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Failing : IEventHandler<Joined>
    {
        public ValueTask HandleAsync(Joined evt, CancellationToken ct) => throw new InvalidOperationException("broken");
    }

    private sealed class Slow(List<string> log, TaskCompletionSource gate) : IEventHandler<Joined>
    {
        public async ValueTask HandleAsync(Joined evt, CancellationToken ct)
        {
            await gate.Task;
            log.Add("slow");
        }
    }

    private sealed class Cancelling(CancellationTokenSource source) : IEventHandler<Joined>
    {
        public ValueTask HandleAsync(Joined evt, CancellationToken ct)
        {
            source.Cancel();
            ct.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
    }

    private static readonly Action<Exception, Type, object> NoErrors =
        (exception, _, _) => Assert.Fail(exception.ToString());

    [Fact]
    public async Task HandlersRunInTheOrderGiven()
    {
        var log = new List<string>();
        var bus = new EventBus([new Recorder("a", log), new Recorder("b", log), new Recorder("c", log)], NoErrors);

        await bus.PublishAsync(new Joined(1), TestContext.Current.CancellationToken);

        Assert.Equal(["a:joined:1", "b:joined:1", "c:joined:1"], log);
    }

    [Fact]
    public async Task OnlyHandlersOfThePublishedTypeGetIt()
    {
        var log = new List<string>();
        var bus = new EventBus([new Recorder("a", log), new Failing()], NoErrors);

        await bus.PublishAsync(new Left(2), TestContext.Current.CancellationToken);

        Assert.Equal(["a:left:2"], log);
    }

    [Fact]
    public async Task AHandlerOfABaseTypeGetsTheDerivedOne()
    {
        var log = new List<string>();
        var bus = new EventBus([new Recorder("a", log)], NoErrors);

        await bus.PublishAsync(new Kicked(3), TestContext.Current.CancellationToken);

        Assert.Equal(["a:kicked:3"], log);
    }

    [Fact]
    public async Task AnEventWithoutHandlersDoesNothing()
    {
        var bus = new EventBus([], NoErrors);

        await bus.PublishAsync(new Joined(1), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AFailingHandlerIsReportedAndTheOthersStillRun()
    {
        var log = new List<string>();
        var errors = new List<(Exception Exception, Type Type, object Handler)>();
        var failing = new Failing();
        var bus = new EventBus([new Recorder("a", log), failing, new Recorder("b", log)],
            (exception, type, handler) => errors.Add((exception, type, handler)));

        await bus.PublishAsync(new Joined(1), TestContext.Current.CancellationToken);

        Assert.Equal(["a:joined:1", "b:joined:1"], log);
        var error = Assert.Single(errors);
        Assert.IsType<InvalidOperationException>(error.Exception);
        Assert.Equal(typeof(Joined), error.Type);
        Assert.Same(failing, error.Handler);
    }

    [Fact]
    public async Task EachHandlerIsAwaitedBeforeTheNext()
    {
        var log = new List<string>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bus = new EventBus([new Slow(log, gate), new Recorder("after", log)], NoErrors);

        var publishing = bus.PublishAsync(new Joined(1), TestContext.Current.CancellationToken).AsTask();

        Assert.Empty(log);
        gate.SetResult();
        await publishing;

        Assert.Equal(["slow", "after:joined:1"], log);
    }

    [Fact]
    public async Task CancellationStopsThePublishAndIsNotReportedAsAFailure()
    {
        var log = new List<string>();
        using var source = new CancellationTokenSource();
        var bus = new EventBus([new Cancelling(source), new Recorder("after", log)], NoErrors);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bus.PublishAsync(new Joined(1), source.Token).AsTask());

        Assert.Empty(log);
    }

    [Fact]
    public async Task TheHandlersFoundOnceServeLaterPublishes()
    {
        var log = new List<string>();
        var bus = new EventBus([new Recorder("a", log)], NoErrors);

        await bus.PublishAsync(new Joined(1), TestContext.Current.CancellationToken);
        await bus.PublishAsync(new Joined(2), TestContext.Current.CancellationToken);

        Assert.Equal(["a:joined:1", "a:joined:2"], log);
    }
}
