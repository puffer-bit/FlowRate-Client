using System.Diagnostics;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Client.GStreamer.Video;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// The pictures and the sound a host gives itself: a <see cref="RawVideoInput"/> encoded as a screen is, and a
/// <see cref="VideoPlayer"/> playing a file into a picture and a stereo sound, in real time.
/// </summary>
internal static class RawVideoSmokeChecks
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "flowrate-raw-video-smoke");

    public static async Task Run()
    {
        CheckEncoding(RawVideoFormat.Bgra);
        CheckEncoding(RawVideoFormat.I420);
        CheckPacking();
        await CheckPlayer();
        Console.WriteLine("Raw video smoke checks passed.");
    }

    private static void CheckEncoding(RawVideoFormat format)
    {
        Console.WriteLine($"Checking a raw {format} picture encoded as a screen...");
        var input = new RawVideoInput(320, 180, 30, format);
        using var capture = GstScreenCapture.Create(input, new ScreenShareSettings { Framerate = 30, MaxHeight = 480 },
                                VideoCodec.H264, "raw_smoke", NullLogger.Instance)
                            ?? throw new InvalidOperationException("Cannot create the capture of a raw picture");
        var encoded = 0;
        var previews = 0;
        capture.EncodedFrameReady += _ => Interlocked.Increment(ref encoded);
        capture.PreviewFrameReady += _ => Interlocked.Increment(ref previews);

        Require(capture.Start(), "Start the capture of a raw picture");

        // Black before the first picture, then the host draws
        var picture = new byte[input.FrameSize];
        Array.Fill(picture, (byte)200);
        var started = Stopwatch.StartNew();

        while (started.Elapsed < TimeSpan.FromSeconds(2))
        {
            input.WriteFrame(picture);
            Thread.Sleep(33);
        }

        var count = Volatile.Read(ref encoded);

        // Paced by the input: 30 a second, give or take the start of the encoder
        Require(count is >= 30 and <= 75, $"A raw {format} picture is encoded at its frame rate: {count} in 2 s");
    }

    private static void CheckPacking()
    {
        // 6x2: rows of the Y plane rounded up to 8 bytes, of U and V (3 wide) up to 4
        byte[] padded = [1, 2, 3, 4, 5, 6, 0, 0, 7, 8, 9, 10, 11, 12, 0, 0, 20, 21, 22, 0, 30, 31, 32, 0];
        Require(VideoPlayer.PackI420(padded, 6, 2).SequenceEqual(new byte[]
                { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 20, 21, 22, 30, 31, 32 }),
            "Padded I420 rows are packed tightly");
    }

    private static async Task CheckPlayer()
    {
        Console.WriteLine("Checking a video file played into a picture and a stereo sound...");
        Directory.CreateDirectory(Folder);
        var file = Path.Combine(Folder, "clip.mp4");
        VideoTranscodeSmokeChecks.Generate(file, 320, 240, 30, 2, "openh264enc ! h264parse", "mp4mux name=mux",
            "opusenc", rotate: false, tagged: false);

        // 16:9 from 4:3: black borders at the sides
        var picture = new RawVideoInput(160, 90, 30);
        var sound = new PcmAudioInput(channels: 2);
        using var capture = new PcmAudioCapture(sound);
        var heard = 0;
        capture.SamplesReady += samples =>
        {
            foreach (var sample in samples)
                if (sample != 0)
                {
                    Interlocked.Increment(ref heard);
                    break;
                }
        };
        Require(capture.Start(), "Start taking the sound of the player");

        using var player = new VideoPlayer(picture, sound);
        var started = Stopwatch.StartNew();
        await player.PlayAsync(file).WaitAsync(TimeSpan.FromSeconds(20));
        var took = started.Elapsed;

        Require(took >= TimeSpan.FromSeconds(1.5), $"The player plays in real time, not as fast as it decodes: {took}");
        Require(picture.TakeFrame() is { } frame && frame.Length == picture.FrameSize, "The player wrote pictures");
        Require(Volatile.Read(ref heard) > 50, $"The player wrote the sound: {heard} pieces with sound");

        // A file without a sound still ends, and a pause holds it
        var silent = Path.Combine(Folder, "silent.mp4");
        VideoTranscodeSmokeChecks.Generate(silent, 320, 240, 30, 1, "openh264enc ! h264parse", "mp4mux name=mux",
            null, rotate: false, tagged: false);
        started.Restart();
        var paused = player.PlayAsync(silent);
        await Task.Delay(200);
        player.Pause();
        await Task.Delay(1500);
        Require(!paused.IsCompleted && player.IsPaused, "A paused video waits");
        player.Resume();
        await paused.WaitAsync(TimeSpan.FromSeconds(10));
        Require(started.Elapsed >= TimeSpan.FromSeconds(2.4), $"A video without a sound ends after its pause: {started.Elapsed}");

        // Played once: the next play starts again, and a stopped one ends at once
        var second = player.PlayAsync(file);
        await Task.Delay(300);
        player.Stop();

        try
        {
            await second.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);

        Console.WriteLine($"  ok: {message}");
    }
}
