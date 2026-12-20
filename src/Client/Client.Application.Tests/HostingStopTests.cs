using Client.Application.Coordinator;
using Client.Application.Tests.Fakes;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Hosting;
using Client.Hosting.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Xunit;

namespace Client.Application.Tests;

public sealed class HostingStopTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    private static async Task<(FlowRateClient Client, FakeGateway Gateway, List<CoordinatorState> Stopped)> ConnectAsync()
    {
        var (gateway, fake) = FakeGateway.Create();
        var session = new CoordinatorSession(gateway, new NoTrustedCertificates(), NullLoggerFactory.Instance);
        var client = new FlowRateClient(new FlowRateServer("server", 1), session,
            new SavedDevices(new InMemorySecretVault()), NullLogger<FlowRateClient>.Instance);
        List<CoordinatorState> stopped = [];
        client.Stopped += state => { lock (stopped) stopped.Add(state); };

        Assert.Equal(CoordinatorState.Connected, await client.ConnectAsync(new RegisterLoginPlan(),
            TestContext.Current.CancellationToken));
        return (client, fake, stopped);
    }

    private static async Task WaitForAsync(Func<bool> condition, string what)
    {
        var deadline = DateTimeOffset.UtcNow + Soon;
        while (!condition())
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, what);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task AServerTurnedOff_StopsTheClient_AsDisconnected()
    {
        var (client, gateway, stopped) = await ConnectAsync();

        gateway.Raise(new ServerRestartEvent(ServerRestartReason.Shutdown, null, "maintenance"));

        await WaitForAsync(() => { lock (stopped) return stopped.Count > 0; }, "Stopped was not raised");
        Assert.Equal([CoordinatorState.Disconnected], stopped);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task DisconnectingItself_RaisesNoStop()
    {
        var (client, _, stopped) = await ConnectAsync();

        await client.DisconnectAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Empty(stopped);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task AHandlerThatThrows_KeepsTheConnection_AndTheOtherHandlers()
    {
        var (client, gateway, _) = await ConnectAsync();
        var received = 0;
        client.Session.TextMessageAdded += (_, _) => throw new InvalidOperationException("bot bug");
        client.Session.TextMessageAdded += (_, _) => Interlocked.Increment(ref received);

        gateway.Raise(new ChatMessageAddedEvent(7, new ChatMessageModel
        {
            Id = 1, ChatId = 7, Revision = 1, SenderUserId = 2, SentTime = DateTimeOffset.UtcNow,
            Images = [], Files = [], Reactions = []
        }));

        await WaitForAsync(() => Volatile.Read(ref received) == 1, "The second handler got nothing");
        Assert.Equal(CoordinatorState.Connected, client.State);
        Assert.Equal(1, gateway.Connects);
        await client.DisposeAsync();
    }
}
