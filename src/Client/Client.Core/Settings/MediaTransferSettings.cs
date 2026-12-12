using Shared.Validation;

namespace Client.Core.Settings;

/// <summary>
/// How this device receives the streams of the others and has its own ones sent over a network that loses packets.
/// The same for every session; what belongs to one screen or camera is picked when it starts.
/// </summary>
public sealed record MediaTransferSettings
{
    /// <summary>A buffer that holds the packets no longer than the network asks for.</summary>
    public const int AutomaticBuffer = 0;

    /// <summary>The least times a picture may be held, in ms.</summary>
    public static IReadOnlyList<int> VideoBufferChoices { get; } = [AutomaticBuffer, 50, 100, 200, 300, 500, 1000, 2000];

    /// <summary>The least times a voice may be held, in ms.</summary>
    public static IReadOnlyList<int> VoiceBufferChoices { get; } = [AutomaticBuffer, 40, 60, 80, 100, 150, 200, 300, 500];

    /// <summary>The least times between two keyframe requests, in ms; 0 passes every one on.</summary>
    public static IReadOnlyList<int> KeyFrameRequestDelayChoices { get; } = [0, 250, 500, 1000, 2000, 5000, 10000];

    /// <summary>Lost packets of the pictures we watch are asked for again. Taken at the next join.</summary>
    public bool IsVideoNackEnabled { get; init; } = true;

    /// <summary>The same for voices and the sound of screen shares.</summary>
    public bool IsAudioNackEnabled { get; init; }

    /// <summary>The least time a picture, and the sound of its screen with it, is held before it shows, in ms.</summary>
    public int VideoBufferMs { get; init; } = AutomaticBuffer;

    /// <summary>The least time a voice is held before it plays, in ms.</summary>
    public int VoiceBufferMs { get; init; } = AutomaticBuffer;

    /// <summary>
    /// The least time between two keyframe requests the server passes on to us, in ms. It merges the ones of all
    /// viewers, so it belongs to the sender of a picture.
    /// </summary>
    public int KeyFrameRequestDelayMs { get; init; } = 1000;

    /// <summary>Our sound carries a copy of the previous packet in each one, to restore single losses.</summary>
    public bool IsFecEnabled { get; init; } = true;

    /// <summary>Our voice sends next to nothing while silent.</summary>
    public bool IsVoiceDtxEnabled { get; init; } = true;

    public MediaTransferSettings Normalize() => this with
    {
        VideoBufferMs = NormalizeBuffer(VideoBufferMs),
        VoiceBufferMs = NormalizeBuffer(VoiceBufferMs),
        KeyFrameRequestDelayMs = Math.Clamp(KeyFrameRequestDelayMs, Limits.KeyFrameRequestDelayMinMs,
            Limits.KeyFrameRequestDelayMaxMs)
    };

    private static int NormalizeBuffer(int milliseconds) => milliseconds <= AutomaticBuffer
        ? AutomaticBuffer
        : Math.Clamp(milliseconds, Limits.JitterBufferMinMs, Limits.JitterBufferMaxMs);

    /// <summary>The settings in effect, read whenever a session is joined or a stream starts.</summary>
    public static MediaTransferSettings Current { get; private set; } = new();

    /// <summary>Raised after <see cref="Current"/> changed, on the thread that changed it.</summary>
    public static event Action? Changed;

    public static void Apply(MediaTransferSettings settings)
    {
        Current = settings.Normalize();
        Changed?.Invoke();
    }
}
