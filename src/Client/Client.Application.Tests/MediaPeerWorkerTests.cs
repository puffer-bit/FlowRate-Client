using System.Collections.Concurrent;
using Client.Application.Ports;
using Client.Core.Settings;
using Client.LibWebRTC.Transport;
using Shared.Enums.WebRTC;
using Xunit;

namespace Client.Application.Tests;

public class MediaPeerWorkerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task StoppingCaptureReachesThePlatformPeerWithoutClosingItsTransport()
    {
        var done = Completion();
        var calls = new ConcurrentQueue<string>();
        using var worker = new MediaPeerWorker(_ => new TestPeer
        {
            StopMicrophoneAction = () => calls.Enqueue("release capture"),
            VolumeAction = () =>
            {
                calls.Enqueue("playback volume");
                done.TrySetResult();
            },
            DisposeAction = () => calls.Enqueue("dispose")
        }, new TestListener());

        worker.StopMicrophone();
        worker.SetVolume("0", 0.5);
        await done.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(["release capture", "playback volume"], calls.ToArray());
    }

    [Fact]
    public async Task NativeCallbackReturnsBeforeApplicationCallbackRuns()
    {
        var nativeReturned = Completion();
        var applicationCalled = Completion();
        var disposed = Completion();
        var listener = new TestListener
        {
            Negotiated = _ =>
            {
                // Models an application lock held by the caller that is inside a native call.
                Assert.True(nativeReturned.Task.IsCompleted);
                applicationCalled.TrySetResult();
            }
        };
        using var worker = new MediaPeerWorker(callbacks => new TestPeer
        {
            NegotiateAction = () =>
            {
                callbacks.OnNegotiated("answer");
                nativeReturned.TrySetResult();
            },
            DisposeAction = () => disposed.TrySetResult()
        }, listener);

        worker.Negotiate("offer", []);
        await applicationCalled.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        worker.Dispose();
        await disposed.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Empty(listener.Errors);
    }

    [Fact]
    public async Task CommandsAndCloseDoNotWaitForBlockedNativeCall()
    {
        var entered = Completion();
        var release = Completion();
        var disposed = Completion();
        var calls = new ConcurrentQueue<string>();
        using var worker = new MediaPeerWorker(_ => new TestPeer
        {
            MicrophoneAction = enabled =>
            {
                calls.Enqueue("microphone");
                entered.TrySetResult();
                Assert.True(release.Task.Wait(Timeout, TestContext.Current.CancellationToken));
            },
            VolumeAction = () => calls.Enqueue("volume"),
            DisposeAction = () =>
            {
                calls.Enqueue("dispose");
                disposed.TrySetResult();
            }
        }, new TestListener());

        try
        {
            worker.SetMicrophoneEnabled(true);
            await entered.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
            worker.SetVolume("0", 0);
            worker.Dispose();
            worker.Dispose();
            worker.SetMicrophoneEnabled(false);
            Assert.False(disposed.Task.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        await disposed.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(["microphone", "dispose"], calls.ToArray());
    }

    [Fact]
    public async Task CommandsStayOrderedAndNegotiationInputsAreCopied()
    {
        var releaseCreation = Completion();
        var done = Completion();
        var calls = new ConcurrentQueue<string>();
        List<SendSection> sends = [new SendSection("0", "audio")];
        using var worker = new MediaPeerWorker(async _ =>
        {
            await releaseCreation.Task;
            return new TestPeer
            {
                MicrophoneAction = enabled => calls.Enqueue(enabled ? "on" : "off"),
                NegotiateInputs = actualSends =>
                {
                    Assert.Equal(new SendSection("0", "audio"), Assert.Single(actualSends));
                    calls.Enqueue("negotiate");
                    done.TrySetResult();
                }
            };
        }, new TestListener());

        worker.SetMicrophoneEnabled(true);
        worker.SetMicrophoneEnabled(false);
        worker.Negotiate("offer", sends);
        sends[0] = new SendSection("changed", "video");
        releaseCreation.TrySetResult();
        await done.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(["on", "off", "negotiate"], calls.ToArray());
    }

    [Fact]
    public async Task FailureIsReportedAndPeerIsReleased()
    {
        var failed = Completion();
        var disposed = Completion();
        var listener = new TestListener
        {
            ConnectionChanged = state =>
            {
                Assert.Equal(WebRTCConnectionState.Failed, state);
                failed.TrySetResult();
            }
        };
        using var worker = new MediaPeerWorker(_ => new TestPeer
        {
            NegotiateAction = () => throw new InvalidOperationException("native failure"),
            DisposeAction = () => disposed.TrySetResult()
        }, listener);

        worker.Negotiate("offer", []);
        await failed.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        await disposed.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("native failure", Assert.Single(listener.Errors));
    }

    [Fact]
    public async Task LateCallbacksAfterCloseAreIgnored()
    {
        var created = new TaskCompletionSource<IMediaPeerListener>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = Completion();
        var listener = new TestListener();
        using var worker = new MediaPeerWorker(callbacks =>
        {
            created.TrySetResult(callbacks);
            return new TestPeer { DisposeAction = () => disposed.TrySetResult() };
        }, listener);
        var callbacks = await created.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        worker.Dispose();
        await disposed.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        callbacks.OnFailed("late failure");
        callbacks.OnNegotiated("late answer");
        Assert.Empty(listener.Errors);
    }

    [Fact]
    public async Task ClosingDuringCreationReleasesPeerWithoutExecutingQueuedCommands()
    {
        var entered = Completion();
        var release = Completion();
        var disposed = Completion();
        var calls = new ConcurrentQueue<string>();
        using var worker = new MediaPeerWorker(async _ =>
        {
            entered.TrySetResult();
            await release.Task;
            return new TestPeer
            {
                MicrophoneAction = _ => calls.Enqueue("microphone"),
                DisposeAction = () => disposed.TrySetResult()
            };
        }, new TestListener());

        await entered.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        worker.SetMicrophoneEnabled(true);
        worker.Dispose();
        release.TrySetResult();
        await disposed.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task CreationFailureIsReportedWithoutWaitingForConnectionTimeout()
    {
        var failed = Completion();
        var listener = new TestListener { ConnectionChanged = _ => failed.TrySetResult() };
        using var worker = new MediaPeerWorker(
            _ => Task.FromException<IMediaPeer>(new InvalidOperationException("permission denied")), listener);

        await failed.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("permission denied", Assert.Single(listener.Errors));
    }

    private static TaskCompletionSource Completion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class TestListener : IMediaPeerListener
    {
        public ConcurrentQueue<string> Errors { get; } = new();
        public Action<string>? Negotiated { get; init; }
        public Action<WebRTCConnectionState>? ConnectionChanged { get; init; }
        public void OnConnectionChanged(WebRTCConnectionState state) => ConnectionChanged?.Invoke(state);
        public void OnNegotiated(string localSdp) => Negotiated?.Invoke(localSdp);
        public void OnOffered(string localSdp) => Offered?.Invoke(localSdp);
        public Action<string>? Offered { get; init; }
        public void OnFailed(string error) => Errors.Enqueue(error);
        public void OnStats(TransportStats stats) { }
    }

    private sealed class TestPeer : IMediaPeer
    {
        public Action? NegotiateAction { get; init; }
        public Action<IReadOnlyList<SendSection>>? NegotiateInputs { get; init; }
        public Action<bool>? MicrophoneAction { get; init; }
        public Action? VolumeAction { get; init; }
        public Action? DisposeAction { get; init; }
        public Action? StopMicrophoneAction { get; init; }
        public void Negotiate(string offer, IReadOnlyList<SendSection> sends)
        {
            NegotiateAction?.Invoke();
            NegotiateInputs?.Invoke(sends);
        }
        public void Offer(IReadOnlyList<SendSection> sends) => NegotiateInputs?.Invoke(sends);
        public void Answer(string answer) => NegotiateAction?.Invoke();
        public void SetMicrophoneEnabled(bool isEnabled) => MicrophoneAction?.Invoke(isEnabled);
        public bool SetMicrophone(AudioInput input, NoiseSuppressionLevel noiseSuppression, bool isEchoCancellationEnabled,
            bool isAutoGainControlEnabled) => true;
        public void SetMicrophoneVolume(double volume) { }
        public void StopMicrophone() => StopMicrophoneAction?.Invoke();
        public void SetVoiceGate(VoiceGateOptions? voiceGate) { }
        public void SetVolume(string mid, double volume) => VolumeAction?.Invoke();
        public void RequestStats(bool isDetailed) { }
        public void Dispose() => DisposeAction?.Invoke();
    }
}
