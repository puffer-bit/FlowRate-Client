using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Localization;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// What the user is told about an error of a voice session.
/// </summary>
public static class HybridSessionMessages
{
    public static string Get(HybridSessionError error)
    {
        var text = Strings.Get(error.Kind switch
        {
            HybridSessionErrorKind.CameraCaptureFailed => "camera.captureFailed",
            HybridSessionErrorKind.TransportStartFailed => "hybrid.error.transportStartFailed",
            HybridSessionErrorKind.DtlsParametersRejected => "hybrid.error.dtlsRejected",
            HybridSessionErrorKind.DtlsParametersSendFailed => "hybrid.error.dtlsSendFailed",
            HybridSessionErrorKind.ScreenCaptureFailed => "hybrid.screen.captureFailed",
            HybridSessionErrorKind.ScreenSoundFailed => "hybrid.screen.soundFailed",
            _ => "hybrid.error.rejoinFailed"
        });

        // A text that ends a sentence is followed by the details as one of their own
        return error.Details == null ? text
            : text.EndsWith('.') || text.EndsWith('。') ? $"{text} {error.Details}"
            : $"{text}: {error.Details}";
    }
}
