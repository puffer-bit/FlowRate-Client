using Client.Core.Coordinator;
using Client.Core.Settings;
using Shared.Enums;

namespace Client.Application.Sessions.Hybrid;

/// <summary>Why a <see cref="HybridSessionConnection"/> ended.</summary>
public enum HybridSessionCloseReason
{
    /// <summary><see cref="HybridSessionConnection.LeaveAsync"/>, or the server took us out without a reason, such
    /// as another device of the account joining in our stead.</summary>
    Left,

    /// <summary>Another user, or the server, removed us: <see cref="HybridSessionClosed.InitiatorUserId"/> and
    /// <see cref="HybridSessionClosed.Message"/> tell who and why.</summary>
    Kicked,

    /// <summary>Another user moved us into <see cref="HybridSessionClosed.TargetSessionId"/>, where the server keeps a
    /// place for us: joining it takes a new connection.</summary>
    MovedOut,

    /// <summary>We waited to be let in, and were turned away.</summary>
    Rejected,

    /// <summary>The session was deleted.</summary>
    Deleted,

    /// <summary>Joining again after a lost transport was refused in a way trying again cannot change; see
    /// <see cref="HybridSessionClosed.Message"/>.</summary>
    Failed,

    /// <summary>The client stopped: banned, its device ended, the server turned off. See
    /// <c>FlowRateClient.Stopped</c>.</summary>
    ClientStopped
}

/// <summary>What of ours did not start; see <see cref="HybridSessionConnection.MediaFailed"/>.</summary>
public enum HybridMediaKind
{
    Voice,
    Screen,
    Camera
}

/// <summary>How a <see cref="HybridSessionConnection"/> behaves where hosts differ.</summary>
public sealed record HybridSessionConnectionOptions
{
    /// <summary>
    /// Whether ending the connection leaves the session on the server. Off for a chat call, which is left through
    /// the call.
    /// </summary>
    public bool LeavesOnClose { get; init; } = true;

    /// <summary>
    /// Whether the pictures received are decoded only while a handler of
    /// <see cref="HybridSessionConnection.ScreenFrameReady"/> or <see cref="HybridSessionConnection.CameraFrameReady"/>
    /// is there; the encoded ones are handed out all the same. On for a connection over a session of its own, off for
    /// one over a session its owner draws from itself.
    /// </summary>
    public bool DecodesOnlyForHandlers { get; init; }

    internal static HybridSessionConnectionOptions Default { get; } = new();
}

/// <param name="InitiatorUserId">Who kicked, moved or rejected us; null when the server did.</param>
/// <param name="Message">The reason given for a kick, or what failed.</param>
/// <param name="TargetSessionId">The session we were moved into.</param>
public sealed record HybridSessionClosed(HybridSessionCloseReason Reason, int? InitiatorUserId = null,
    string? Message = null, int? TargetSessionId = null);

/// <summary>The server refused to let us into a hybrid session.</summary>
public sealed class HybridSessionJoinException(string sessionName, RequestResult result)
    : InvalidOperationException($"Cannot join the hybrid session \"{sessionName}\": {result.Error?.ToString() ?? "no answer"}")
{
    /// <summary>The answer of the server, whether it was a rejection of the client as a whole among them.</summary>
    public RequestResult Result { get; } = result;

    /// <summary>Why: <see cref="ErrorCode.SessionFull"/>, <see cref="ErrorCode.SFUUnavailable"/>, missing permissions
    /// and so on; null when the server did not answer.</summary>
    public ErrorCode? Error => Result.Error;
}

/// <summary>How a voice is sent; see <see cref="HybridSessionConnection.StartVoiceAsync"/>.</summary>
/// <remarks>
/// The processing applies to a capture device, a file or a tone, and is off by default: the sound of a bot is
/// meant as it is. A <c>PcmAudioInput</c> is never processed.
/// </remarks>
public sealed record HybridVoiceOptions
{
    /// <summary>The gain, 1 keeps the sound as it is.</summary>
    public double Volume { get; init; } = 1;

    /// <summary>Start muted; <see cref="HybridSessionConnection.SetMicrophoneMutedAsync"/> turns it on.</summary>
    public bool IsMuted { get; init; }

    public NoiseSuppressionLevel NoiseSuppression { get; init; } = NoiseSuppressionLevel.Off;

    public bool AutoGainControl { get; init; }

    public bool EchoCancellation { get; init; }

    /// <summary>Send only while the sound is loud enough, or always when null.</summary>
    public VoiceGateOptions? VoiceGate { get; init; }

    internal static HybridVoiceOptions Default { get; } = new();
}

internal static class RequestResults
{
    public static RequestResult Of(bool isDone) => isDone ? RequestResult.Success : ErrorCode.Internal;
}
