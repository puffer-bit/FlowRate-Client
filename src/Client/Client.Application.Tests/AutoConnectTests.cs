using Client.Application.Coordinator;
using Client.Application.Settings;
using Client.Core.Coordinator;
using Client.Core.Settings;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Main;
using Microsoft.Extensions.Logging.Abstractions;
using ReactiveUI;
using Xunit;

namespace Client.Application.Tests;

public class AutoConnectTests
{
    private static readonly SavedCoordinatorModel Server = new() { CoordinatorId = "c1", Address = "host", Port = 1 };

    private static readonly SavedUserModel DeviceUser = new()
    {
        CoordinatorId = "c1", Id = 5, Username = "anna", DeviceId = Guid.NewGuid(), DeviceKey = "key"
    };

    private sealed class FakeSession
    {
        public required Queue<CoordinatorState> States { get; init; }
        public CoordinatorState State { get; private set; } = CoordinatorState.Disconnected;
        public int Connects { get; private set; }
        public bool IsDisposed { get; private set; }

        public ICoordinatorSession Create() => ChatHistoryWindowTests.Proxy<ICoordinatorSession>((name, _) =>
        {
            switch (name)
            {
                case "Connect":
                    Connects++;
                    State = States.Dequeue();
                    return Task.CompletedTask;
                case "get_ConnectionStatus":
                    return State;
                case "Dispose":
                    IsDisposed = true;
                    return null;
                case "GetCurrentUserCredentials":
                    return DeviceUser;
                case "TakeNewRecoveryPhrase":
                    return null;
                case "Disconnect":
                    return Task.CompletedTask;
                default:
                    throw new InvalidOperationException(name);
            }
        });
    }

    private static AutoConnectVM Create(FakeSession fake, List<string> saved, Func<bool>? isReplaced = null)
    {
        TestUiThread.Initialize();
        var session = fake.Create();
        var factory = ChatHistoryWindowTests.Proxy<ICoordinatorFactory>((_, _) => session);
        var accounting = ChatHistoryWindowTests.Proxy<IAccountingService>((name, _) =>
        {
            saved.Add(name);
            return Task.CompletedTask;
        });
        var behavior = ChatHistoryWindowTests.Proxy<IBehaviorService>((name, _) =>
        {
            saved.Add(name);
            return Task.CompletedTask;
        });
        return new AutoConnectVM(factory, accounting, behavior, new StatusLineVM(),
            new Interaction<MessageBoxVM, Result>(), _ => { }, isReplaced ?? (() => false), (_, _) => { },
            NullLogger.Instance);
    }

    // The status line fades on the UI thread
    private static Task<AutoConnectResult> ConnectAsync(AutoConnectVM vm, SavedUserModel user) =>
        TestUiThread.PumpAsync(() => vm.ConnectAsync(Server, user, TestContext.Current.CancellationToken));

    [Fact]
    public async Task AccountWithoutDeviceNeedsLogin()
    {
        var fake = new FakeSession { States = new() };
        var vm = Create(fake, []);

        var result = await ConnectAsync(vm, new SavedUserModel { CoordinatorId = "c1", Id = 5, Username = "anna" });

        Assert.Equal(AutoConnectOutcome.NeedsLogin, result.Outcome);
        Assert.Equal(0, fake.Connects);
    }

    [Fact]
    public async Task FailureTheNetworkExplainsIsTriedAgain()
    {
        var fake = new FakeSession { States = new([CoordinatorState.Failed, CoordinatorState.Connected]) };
        var saved = new List<string>();
        var vm = Create(fake, saved);

        var result = await ConnectAsync(vm, DeviceUser);

        Assert.Equal(AutoConnectOutcome.Connected, result.Outcome);
        Assert.NotNull(result.Session);
        Assert.Equal(2, fake.Connects);
        Assert.False(fake.IsDisposed);
        Assert.Contains(nameof(IAccountingService.SaveCoordinatorInstanceAsync), saved);
        Assert.Contains(nameof(IBehaviorService.RecordConnectionAsync), saved);
    }

    [Fact]
    public async Task DeviceEndedForgetsItAndNeedsLogin()
    {
        var fake = new FakeSession { States = new([CoordinatorState.DeviceEnded]) };
        var saved = new List<string>();
        var vm = Create(fake, saved);

        var result = await ConnectAsync(vm, DeviceUser);

        Assert.Equal(AutoConnectOutcome.NeedsLogin, result.Outcome);
        Assert.True(fake.IsDisposed);
        Assert.Contains(nameof(IAccountingService.ForgetDeviceAsync), saved);
    }

    [Fact]
    public async Task ReplacedConnectionIsGivenUp()
    {
        var fake = new FakeSession { States = new([CoordinatorState.Connected]) };
        var saved = new List<string>();
        var vm = Create(fake, saved, isReplaced: () => true);

        var result = await ConnectAsync(vm, DeviceUser);

        Assert.Equal(AutoConnectOutcome.GaveUp, result.Outcome);
        Assert.Null(result.Session);
        Assert.True(fake.IsDisposed);
        Assert.Empty(saved);
    }
}
