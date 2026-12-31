using System.Reflection;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Xunit;

namespace Client.Application.Tests;

public sealed class HybridSessionNodeWaitingTests
{
    private static readonly TransportParameters Parameters = new("localhost", 40000,
        new DtlsParameters("auto", []), new IceParameters("ufrag", "password", []));

    private static (HybridSession Session, Stub Coordinator, Stub Transport) CreateSession(
        Func<Task<RequestResult<TransportParameters?>>> join, Func<CoordinatorState>? coordinatorState = null,
        Func<WebRTCConnectionState>? transportState = null)
    {
        var coordinator = DispatchProxy.Create<ICoordinatorSession, Stub>();
        var coordinatorStub = (Stub)(object)coordinator;
        coordinatorStub.Call = (name, _) => name switch
        {
            "get_ConnectionStatus" => coordinatorState?.Invoke() ?? CoordinatorState.Connected,
            "get_CoordinatorModel" => null,
            nameof(ICoordinatorSession.JoinHybridSession) => join(),
            _ => throw new NotSupportedException(name)
        };
        var transport = DispatchProxy.Create<IWebRTCTransport, Stub>();
        var transportStub = (Stub)(object)transport;
        transportStub.Call = (name, _) => name switch
        {
            "get_ConnectionState" => transportState?.Invoke() ?? WebRTCConnectionState.New,
            nameof(IWebRTCTransport.Connect) => true,
            nameof(IWebRTCTransport.WaitUntilConnectedAsync) => Task.FromResult(true),
            nameof(IWebRTCTransport.SetInboundVoiceMuted) or nameof(IDisposable.Dispose) => null,
            _ => throw new NotSupportedException(name)
        };
        var factory = DispatchProxy.Create<IWebRTCTransportFactory, Stub>();
        ((Stub)(object)factory).Call = (_, _) => transport;
        var model = new HybridSessionModel
        {
            Id = 1, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid,
            EngineType = WebRTCEngine.Mediasoup
        };
        return (new HybridSession(model, coordinator, factory, NullLogger<HybridSession>.Instance),
            coordinatorStub, transportStub);
    }

    [Fact]
    public async Task JoinWithoutTransport_WaitsWithoutStartingMedia_ThenRecoversOnNodeNotification()
    {
        var (session, coordinator, transport) = CreateSession(() =>
            Task.FromResult(new RequestResult<TransportParameters?>(Parameters)));
        using (session)
        {
            var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.StateChanged += state =>
            {
                if (state == HybridSessionState.Connected) connected.TrySetResult();
            };

            session.Connect(null);

            Assert.Equal(HybridSessionState.WaitingForSfuNode, session.State);
            await transport.WaitingObserved.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.DoesNotContain(nameof(IWebRTCTransport.Connect), transport.Calls);

            coordinator.Raise("HybridSessionNodeChanged", new SessionNodeStateChangedEvent(1, HybridSessionNodeState.Active));
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(HybridSessionState.Connected, session.State);
            Assert.Contains(nameof(IWebRTCTransport.Connect), transport.Calls);
        }
    }

    [Fact]
    public async Task RejoinWithoutTransport_KeepsWaitingAndAcceptsALaterRecovery()
    {
        var repliedWithoutTransport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var available = false;
        var (session, coordinator, transport) = CreateSession(() =>
        {
            repliedWithoutTransport.TrySetResult();
            return Task.FromResult(new RequestResult<TransportParameters?>(available ? Parameters : null));
        });
        using (session)
        {
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.StateChanged += state =>
            {
                if (state == HybridSessionState.WaitingForSfuNode) waiting.TrySetResult();
                if (state == HybridSessionState.Connected) connected.TrySetResult();
            };

            coordinator.Raise("HybridSessionNodeChanged", new SessionNodeReplacedEvent(1));
            await repliedWithoutTransport.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await transport.WaitingObserved.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.DoesNotContain(nameof(IWebRTCTransport.Connect), transport.Calls);

            available = true;
            coordinator.Raise("HybridSessionNodeChanged", new SessionNodeStateChangedEvent(1, HybridSessionNodeState.Active));
            await connected.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(HybridSessionState.Connected, session.State);
        }
    }

    [Fact]
    public async Task ReturnedCoordinator_CutsThePauseShort()
    {
        var coordinatorState = CoordinatorState.Reconnecting;
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (session, coordinator, transport) = CreateSession(() =>
        {
            joined.TrySetResult();
            return Task.FromResult(new RequestResult<TransportParameters?>(Parameters));
        }, () => coordinatorState);
        using (session)
        {
            transport.RaiseEvent("ConnectionStateChanged", WebRTCConnectionState.Failed);

            // The attempts at 0 and 2 s are skipped, the next one is at least 4 s away
            await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.False(joined.Task.IsCompleted);

            coordinatorState = CoordinatorState.Connected;
            coordinator.RaiseEvent("StateChanged", CoordinatorState.Connected);
            await joined.Task.WaitAsync(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task DisconnectedTransport_ThatComesBackInTime_IsKept()
    {
        var transportState = WebRTCConnectionState.Disconnected;
        var joins = 0;
        var (session, _, transport) = CreateSession(() =>
        {
            joins++;
            return Task.FromResult(new RequestResult<TransportParameters?>(Parameters));
        }, transportState: () => transportState);
        using (session)
        {
            var states = new System.Collections.Concurrent.ConcurrentQueue<HybridSessionState>();
            session.StateChanged += states.Enqueue;
            transport.RaiseEvent("ConnectionStateChanged", transportState);

            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            transportState = WebRTCConnectionState.Connected;
            transport.RaiseEvent("ConnectionStateChanged", transportState);
            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

            Assert.Equal(0, joins);
            Assert.Equal([HybridSessionState.Reconnecting, HybridSessionState.Connected], states);
        }
    }

    [Fact]
    public async Task DisconnectedTransport_ThatFails_IsReplacedAtOnce()
    {
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (session, _, transport) = CreateSession(() =>
        {
            joined.TrySetResult();
            return Task.FromResult(new RequestResult<TransportParameters?>(Parameters));
        });
        using (session)
        {
            transport.RaiseEvent("ConnectionStateChanged", WebRTCConnectionState.Disconnected);
            await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
            Assert.False(joined.Task.IsCompleted);

            transport.RaiseEvent("ConnectionStateChanged", WebRTCConnectionState.Failed);
            await joined.Task.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        }
    }

    public class Stub : DispatchProxy
    {
        public Func<string, object?[]?, object?> Call { get; set; } = null!;

        /// <summary>For a stub of the coordinator: the users blocked by the current one.</summary>
        public HashSet<int> BlockedUsers { get; } = [];
        public System.Collections.Concurrent.ConcurrentQueue<string> Calls { get; } = new();
        public TaskCompletionSource WaitingObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Dictionary<string, Delegate?> _events = [];

        public void RaiseEvent(string name, params object?[] values) =>
            _events.GetValueOrDefault(name)?.DynamicInvoke(values);

        public void Raise(string name, HybridSessionNodeEvent value) =>
            ((Action<HybridSessionNodeEvent>?)_events.GetValueOrDefault(name))?.Invoke(value);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var name = targetMethod!.Name;
            if (name.StartsWith("add_"))
            {
                _events[name[4..]] = Delegate.Combine(_events.GetValueOrDefault(name[4..]), (Delegate?)args![0]);
                return null;
            }
            if (name.StartsWith("remove_"))
            {
                _events[name[7..]] = Delegate.Remove(_events.GetValueOrDefault(name[7..]), (Delegate?)args![0]);
                return null;
            }
            switch (name)
            {
                case nameof(ICoordinatorSession.IsBlocked):
                    return BlockedUsers.Contains((int)args![0]!);
                case "get_UserRelations":
                    return BlockedUsers.Select(id => new Client.Core.Users.UserRelation(
                        new Client.Core.Users.UserModel { Id = id, CoordinatorInstanceId = "c", Username = $"user{id}" },
                        false, true)).ToList();
            }
            Calls.Enqueue(name);
            if (name == "get_ConnectionState") WaitingObserved.TrySetResult();
            return Call(name, args);
        }
    }
}
