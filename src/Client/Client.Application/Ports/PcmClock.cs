using System.Diagnostics;

namespace Client.Application.Ports;

/// <summary>Takes a piece of a <see cref="PcmAudioInput"/> every 10 ms, held to the clock.</summary>
internal static class PcmClock
{
    // A pause longer than this, of the machine or of a debugger, is not made up for: the sound goes on from now
    private static readonly TimeSpan MaxLag = TimeSpan.FromMilliseconds(200);

    /// <summary>Calls <paramref name="tick"/> every 10 ms until <paramref name="stop"/> is set.</summary>
    public static void Run(ManualResetEventSlim stop, Action tick)
    {
        var clock = Stopwatch.StartNew();
        long sent = 0;

        while (!stop.IsSet)
        {
            var wait = TimeSpan.FromMilliseconds(sent * 10) - clock.Elapsed;

            if (wait > TimeSpan.Zero)
            {
                stop.Wait(wait);
                continue;
            }

            if (-wait > MaxLag)
                sent = (long)(clock.Elapsed.TotalMilliseconds / 10);

            try
            {
                tick();
            }
            catch
            {
                // The transport catches its own; a failure must not stop the sound
            }

            sent++;
        }
    }
}
