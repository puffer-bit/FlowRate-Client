using Client.Application.Coordinator;
using Client.Application.Tests.Fakes;
using Client.Core.Coordinator;
using Client.Core.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Shared.Protocol;
using Xunit;

namespace Client.Application.Tests;

public sealed class CoordinatorSessionRelationsTests
{
    private readonly FakeGateway _gateway;
    private readonly CoordinatorSession _session;
    private int _changes;

    public CoordinatorSessionRelationsTests()
    {
        (var gateway, _gateway) = FakeGateway.Create();
        _gateway.Features = [ServerFeatures.UserRelations];
        _gateway.Relations[2] = Relation(2, isContact: true);
        _gateway.Relations[3] = Relation(3, isBlocked: true);
        _session = new CoordinatorSession(gateway, new NoTrustedCertificates(), NullLoggerFactory.Instance);
        _session.UserRelationsChanged += () => _changes++;
    }

    private static UserRelation Relation(int id, bool isContact = false, bool isBlocked = false) =>
        new(new UserModel { Id = id, CoordinatorInstanceId = FakeGateway.CoordinatorId, Username = $"user{id}" },
            isContact, isBlocked);

    private Task Connect() => _session.Connect("server", 1, null, new RegisterLoginPlan());

    [Fact]
    public async Task Login_LoadsTheContactsAndTheBlocked()
    {
        await Connect();

        Assert.True(_session.HasUserRelations);
        Assert.True(_session.IsContact(2));
        Assert.False(_session.IsBlocked(2));
        Assert.True(_session.IsBlocked(3));
        Assert.Equal(1, _changes);
    }

    [Fact]
    public async Task AServerWithoutTheFeature_IsAskedForNothing()
    {
        _gateway.Features = [];
        _gateway.RelationsError = ErrorCode.Internal;
        await Connect();

        Assert.False(_session.HasUserRelations);
        Assert.Empty(_session.UserRelations);
        Assert.Equal(ErrorCode.FeatureDisabled, (await _session.SetBlocked(2, true)).Error);
    }

    [Fact]
    public async Task ARefusedList_DoesNotStopTheLogin()
    {
        _gateway.RelationsError = ErrorCode.Internal;
        await Connect();

        Assert.True(_session.HasUserRelations);
        Assert.Empty(_session.UserRelations);
    }

    [Fact]
    public async Task ABlockedContact_StaysAContact_AndTheRepeatedNoticeChangesNothing()
    {
        await Connect();
        _changes = 0;

        Assert.True((await _session.SetBlocked(2, true)).IsSuccess);
        _gateway.Raise(new UserRelationChangedEvent(Relation(2, isContact: true, isBlocked: true)));

        Assert.True(_session.IsContact(2));
        Assert.True(_session.IsBlocked(2));
        Assert.Equal(1, _changes);
    }

    [Fact]
    public async Task AChangeFromAnotherDevice_IsTaken_AndAnEmptyRelationForgotten()
    {
        await Connect();
        _changes = 0;

        _gateway.Raise(new UserRelationChangedEvent(Relation(3)));

        Assert.False(_session.IsBlocked(3));
        Assert.Equal(2, Assert.Single(_session.UserRelations).User.Id);
        Assert.Equal(1, _changes);
    }

    [Fact]
    public async Task ARefusedChange_IsReportedAndNotKept()
    {
        await Connect();
        _gateway.RelationsError = ErrorCode.TooManyUserRelations;

        Assert.Equal(ErrorCode.TooManyUserRelations, (await _session.SetContact(4, true)).Error);
        Assert.False(_session.IsContact(4));
    }
}
