namespace Client.Application.Sessions.Hybrid;

public enum HybridSessionErrorKind
{
    CameraCaptureFailed,
    TransportStartFailed,
    DtlsParametersRejected,
    DtlsParametersSendFailed,
    RejoinFailed,

    /// <summary>The running screen share ended: its source or its encoder failed.</summary>
    ScreenCaptureFailed,

    /// <summary>The sound of the running screen share failed; the picture goes on.</summary>
    ScreenSoundFailed
}

/// <summary>
/// What went wrong in a voice session. The interface words <see cref="Kind"/> for the user.
/// </summary>
/// <param name="Details">A result code or the message of an exception, as a technical detail.</param>
public sealed record HybridSessionError(HybridSessionErrorKind Kind, string? Details = null);
