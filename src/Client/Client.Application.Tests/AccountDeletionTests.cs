using Client.Application.Coordinator;
using Client.Application.Ports.Repositories;
using Client.Application.Tests.Fakes;
using Client.Core.Coordinator;
using Client.Core.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Xunit;

namespace Client.Application.Tests;

public sealed class AccountDeletionTests
{
    private readonly FakeGateway _gateway;
    private readonly CoordinatorSession _session;
    private int _deleted;

    public AccountDeletionTests()
    {
        (var gateway, _gateway) = FakeGateway.Create();
        _session = new CoordinatorSession(gateway, new NoTrustedCertificates(), NullLoggerFactory.Instance)
        {
            SuspendDelay = TimeSpan.Zero
        };
        _session.AccountDeleted += () => _deleted++;
    }

    [Fact]
    public async Task Deleting_TellsItOnce_AndStaysOffline()
    {
        await _session.Connect("server", 1, null, new RegisterLoginPlan());
        var userId = _session.GetCurrentUser().Id;

        var result = await _session.DeleteAccount(new AccountProof(null, null));
        // The server tells every connection of the user, the one that asked too
        _gateway.Raise(new UserDeletedEvent(userId));
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, _deleted);
        Assert.Equal(CoordinatorState.Disconnected, _session.ConnectionStatus);
        Assert.False(_gateway.IsOpen);
    }

    [Fact]
    public async Task RefusedProof_KeepsTheAccountOnline()
    {
        await _session.Connect("server", 1, null, new RegisterLoginPlan());
        _gateway.DeleteAccountError = ErrorCode.ProofRequired;

        var result = await _session.DeleteAccount(new AccountProof("wrong", null));

        Assert.Equal(ErrorCode.ProofRequired, result.Error);
        Assert.Equal(0, _deleted);
        Assert.Equal(CoordinatorState.Connected, _session.ConnectionStatus);
    }

    [Fact]
    public async Task DeletedElsewhere_TellsIt_AndStaysOffline()
    {
        await _session.Connect("server", 1, null, new RegisterLoginPlan());

        _gateway.Raise(new UserDeletedEvent(_session.GetCurrentUser().Id));
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(1, _deleted);
        Assert.Equal(CoordinatorState.Disconnected, _session.ConnectionStatus);
    }

    [Fact]
    public async Task AnotherUserDeleted_ChangesNothingHere()
    {
        await _session.Connect("server", 1, null, new RegisterLoginPlan());

        _gateway.Raise(new UserDeletedEvent(_session.GetCurrentUser().Id + 1));
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(0, _deleted);
        Assert.Equal(CoordinatorState.Connected, _session.ConnectionStatus);
    }
}
