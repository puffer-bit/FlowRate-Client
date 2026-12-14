using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gst;
using Client.Application.Ports;
using Client.GStreamer.Interop;

namespace Client.GStreamer.Audio;

/// <summary>
/// Plays audio files as a live source that loops forever, or plays them once where the runtime
/// cannot loop them.
/// </summary>
/// <remarks>
/// A file is decoded once into raw 48 kHz mono PCM. Looping a raw file is the only way that keeps the
/// timestamps continuous: parsers of container formats end the stream after the first pass, and
/// seeking back would reset the running time downstream. <c>multifilesrc</c> hands over the whole
/// file in one buffer, so the stream is cut into 20 ms frames and paced by the clock before it
/// reaches the encoder.
/// </remarks>
public static class FileAudioSource
{
    public const int SampleRate = 48000;

    // {0} is the source: multifilesrc where the runtime has it, see FileSource
    private const string PlaybackDescription =
        "{0} name=file ! " +
        "rawaudioparse use-sink-caps=false format=pcm pcm-format=s16le sample-rate=48000 num-channels=1 ! " +
        "audiobuffersplit output-buffer-duration=1/50 ! clocksync";

    // The bundled runtime leaves out the multifile plugin, and the file is then played once
    private static string FileSource => ElementFactory.Find("multifilesrc") != null ? "multifilesrc loop=true" : "filesrc";

    private const string ToneDescription = "audiotestsrc is-live=true wave=sine freq={0} volume=0.25";

    /// <summary>
    /// Decodes <paramref name="path"/> into raw 48 kHz mono S16LE audio next to the temp directory.
    /// </summary>
    /// <param name="rawSampleRate">
    /// Sample rate of a raw 16-bit PCM input, which carries no header. Null for files GStreamer can
    /// recognize by itself (wav, mp3, ogg, flac and so on).
    /// </param>
    /// <param name="rawChannels">Channel count of a raw input.</param>
    /// <returns>Path of the prepared file.</returns>
    public static Task<string> PrepareAsync(string path, int? rawSampleRate = null, int rawChannels = 1,
        CancellationToken cancellationToken = default)
    {
        return System.Threading.Tasks.Task.Run(() => Prepare(path, rawSampleRate, rawChannels, cancellationToken),
            cancellationToken);
    }

    private static string Prepare(string path, int? rawSampleRate, int rawChannels,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);

        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Audio file not found", fullPath);

        var info = new FileInfo(fullPath);
        var key = $"{fullPath}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{rawSampleRate}|{rawChannels}";
        // string.GetHashCode changes between runs, which would defeat the cache
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        var output = Path.Combine(Path.GetTempPath(), $"flowrate-audio-{hash}.pcm");

        // Decoding a long file takes a moment, so the result is kept for the next run
        if (File.Exists(output) && new FileInfo(output).Length > 0)
            return output;

        var decoder = rawSampleRate.HasValue
            ? string.Format(CultureInfo.InvariantCulture,
                "rawaudioparse use-sink-caps=false format=pcm pcm-format=s16le sample-rate={0} num-channels={1}",
                rawSampleRate.Value, rawChannels)
            : "decodebin";

        var description = $"filesrc name=file ! {decoder} ! audioconvert ! audioresample ! " +
                          $"audio/x-raw,format=S16LE,rate={SampleRate},channels=1 ! filesink name=output";

        var temporary = output + ".part";

        using var pipeline = (Pipeline)Global.ParseLaunch(description);
        using (var file = pipeline.GetByName("file"))
            file?.SetProperty("location", fullPath);

        using (var sink = pipeline.GetByName("output"))
            sink?.SetProperty("location", temporary);

        using var bus = pipeline.GetBus();
        GstWaitResult result;

        try
        {
            result = pipeline.SetState(State.Playing) == StateChangeReturn.Failure
                ? new GstWaitResult(false, bus.TakeError())
                : bus.WaitFor(MessageType.Eos, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            pipeline.SetState(State.Null);
            File.Delete(temporary);
            throw;
        }

        pipeline.SetState(State.Null);

        if (!result.IsReached || !File.Exists(temporary) || new FileInfo(temporary).Length == 0)
        {
            File.Delete(temporary);
            throw new GstPipelineException(rawSampleRate.HasValue
                ? $"Failed to read {fullPath} as raw PCM"
                : $"Failed to decode {fullPath} (for raw PCM pass its sample rate)", result.Failure);
        }

        File.Move(temporary, output, true);

        return output;
    }

    /// <summary>
    /// Creates the source element for an input that is not a capture device.
    /// </summary>
    /// <returns>An element with a single src pad of raw audio, or null when an element is missing.</returns>
    public static Element? CreateElement(AudioInput input)
    {
        switch (input)
        {
            case FileAudioInput file:
            {
                var bin = Global.ParseBinFromDescription(string.Format(PlaybackDescription, FileSource), true);

                if (bin == null)
                    return null;

                using (var source = bin.GetByName("file"))
                    source?.SetProperty("location", file.PreparedPcmPath);

                return bin;
            }

            case ToneAudioInput tone:
                return Global.ParseBinFromDescription(
                    string.Format(CultureInfo.InvariantCulture, ToneDescription, tone.Frequency), true);

            default:
                return null;
        }
    }
}
