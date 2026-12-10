namespace Client.Application.Ports;

/// <summary>
/// The sound of a shown screen from a <see cref="PcmAudioInput"/>: takes 10 ms of it at a time on a thread of its
/// own, paced by the clock, in stereo as <see cref="IAudioCapture"/> hands it on; a mono input is heard on both
/// sides. Made by a transport for the input; a host uses the input.
/// </summary>
public sealed class PcmAudioCapture(PcmAudioInput input) : IAudioCapture
{
    private readonly ManualResetEventSlim _stop = new();
    private Thread? _thread;

    public event AudioSamplesHandler? SamplesReady;

    public bool Start()
    {
        if (_thread != null || _stop.IsSet)
            return false;

        _thread = new Thread(Run) { IsBackground = true, Name = "FlowRate PCM screen sound" };
        _thread.Start();
        return true;
    }

    private void Run()
    {
        var frame = new short[PcmAudioInput.FrameSamples * IAudioCapture.Channels];

        PcmClock.Run(_stop, () =>
        {
            input.Read(frame, IAudioCapture.Channels);
            SamplesReady?.Invoke(frame);
        });
    }

    public void Dispose()
    {
        _stop.Set();

        // Not from the thread itself: a handler may dispose the capture
        if (_thread is { } thread && thread != Thread.CurrentThread)
            thread.Join();
    }
}
