using System.Diagnostics;
using Client.Core.Media;
using Client.Core.Settings;

namespace Client.Application.Ports;

/// <summary>
/// The voice of a <see cref="PcmAudioInput"/>: takes 10 ms of it at a time on a thread of its own, paced by the
/// clock, and hands it on as a microphone would, mono at 48 kHz. Nothing processes it: no noise suppression, no
/// voice gate, the sound goes out as the host wrote it. Made by a transport for the input; a host uses the input.
/// </summary>
public sealed class PcmMicrophone : IProcessedMicrophone
{
    // A pause longer than this, of the machine or of a debugger, is not made up for: the sound goes on from now
    private static readonly TimeSpan MaxLag = TimeSpan.FromMilliseconds(200);

    private readonly PcmAudioInput _input;
    private readonly ManualResetEventSlim _stop = new();
    private Thread? _thread;
    private double _volume;
    private int _peak;

    public PcmMicrophone(PcmAudioInput input, double volume)
    {
        _input = input;
        _volume = volume;
    }

    public event AudioSamplesHandler? SamplesReady;

    public bool Start()
    {
        if (_thread != null || _stop.IsSet)
            return false;

        _thread = new Thread(Run) { IsBackground = true, Name = "FlowRate PCM voice" };
        _thread.Start();
        return true;
    }

    public void SetVolume(double volume) => Volatile.Write(ref _volume, volume);

    // Nothing to gate: the host decides itself what it sends
    public void SetVoiceGate(VoiceGateOptions? options)
    {
    }

    public double TakeLevel() => Math.Min(1, Interlocked.Exchange(ref _peak, 0) / 32768.0);

    public VoiceGateSummary? TakeGateSummary() => null;

    private void Run()
    {
        var frame = new short[PcmAudioInput.FrameSamples];
        var clock = Stopwatch.StartNew();
        long sent = 0;

        while (!_stop.IsSet)
        {
            var wait = TimeSpan.FromMilliseconds(sent * 10) - clock.Elapsed;

            if (wait > TimeSpan.Zero)
            {
                _stop.Wait(wait);
                continue;
            }

            if (-wait > MaxLag)
                sent = (long)(clock.Elapsed.TotalMilliseconds / 10);

            _input.Read(frame);
            Scale(frame, Volatile.Read(ref _volume));

            try
            {
                SamplesReady?.Invoke(frame);
            }
            catch
            {
                // The transport catches its own; a failure must not stop the voice
            }

            sent++;
        }
    }

    private void Scale(Span<short> frame, double volume)
    {
        var peak = 0;

        for (var index = 0; index < frame.Length; index++)
        {
            var sample = volume == 1 ? frame[index] : Math.Clamp((int)(frame[index] * volume), short.MinValue, short.MaxValue);
            frame[index] = (short)sample;
            peak = Math.Max(peak, Math.Abs(sample));
        }

        for (var previous = Volatile.Read(ref _peak);
             peak > previous && Interlocked.CompareExchange(ref _peak, peak, previous) != previous;
             previous = Volatile.Read(ref _peak))
        {
        }
    }

    public void Dispose()
    {
        _stop.Set();

        // Not from the thread itself: a handler may dispose the microphone
        if (_thread is { } thread && thread != Thread.CurrentThread)
            thread.Join();
    }
}
