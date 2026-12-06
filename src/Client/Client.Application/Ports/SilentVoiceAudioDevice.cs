using Client.Core.Media;
using Client.Core.Settings;

namespace Client.Application.Ports;

/// <summary>
/// A sound device without speakers or a microphone: takes the mixed voices every 10 ms, held to the clock, and drops
/// them, so that they keep flowing to the receivers of each voice and to the speaking indicators. A microphone is
/// only a <see cref="PcmAudioInput"/>, which the transport takes itself.
/// </summary>
public sealed class SilentVoiceAudioDevice : IVoiceAudioDevice, IDisposable
{
    private readonly Lock _lock = new();
    private ManualResetEventSlim? _stop;
    private Thread? _thread;

    // Never raised: nothing here can fail
    public event Action<string>? Failed
    {
        add { }
        remove { }
    }

    public bool StartPlayback(AudioPlayoutHandler read)
    {
        lock (_lock)
        {
            if (_thread != null)
                return true;

            var stop = new ManualResetEventSlim();
            var frame = new short[960];
            _stop = stop;
            _thread = new Thread(() => PcmClock.Run(stop, () => read(frame)))
            {
                IsBackground = true, Name = "FlowRate silent playback"
            };
            _thread.Start();
            return true;
        }
    }

    public void StopPlayback()
    {
        Thread? thread;
        ManualResetEventSlim? stop;

        lock (_lock)
        {
            thread = _thread;
            stop = _stop;
            _thread = null;
            _stop = null;
        }

        stop?.Set();

        // Not from the thread itself: the transport may stop the playback while it hands a voice out
        if (thread != null && thread != Thread.CurrentThread)
            thread.Join();

        stop?.Dispose();
    }

    public IProcessedMicrophone? CreateMicrophone(AudioInput input, double volume, NoiseSuppressionLevel suppression,
        VoiceGateOptions? gate, bool echoCancellation, bool autoGainControl) =>
        input is PcmAudioInput pcm ? new PcmMicrophone(pcm, volume) : null;

    public void Dispose() => StopPlayback();
}
