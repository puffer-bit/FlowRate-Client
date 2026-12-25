using System.Reflection;
using Client.Application.Ports;
using Client.Core.Media;
using Client.GStreamer.Audio;
using Client.GStreamer.Interop;
using Client.GStreamer.Video;
using Client.GStreamer.Video.Transcoding;
using Gst;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// The reason of a failure reaches the one who is told of it: a pipeline that does not start, files that
/// are missing or are no media.
/// </summary>
internal static class PipelineFailureSmokeChecks
{
    private static readonly string Missing = Path.Combine(Path.GetTempPath(), "flowrate-no-such-file.bin");

    public static void Run()
    {
        // Many times: the reason used to be lost only when the pipeline was stopped before the thread woke up
        for (var attempt = 0; attempt < 50; attempt++)
            CheckFailedStart();

        Console.WriteLine("  ok: A pipeline that does not start tells why");
        CheckBinOfFailure();
        Console.WriteLine("  ok: A failure is told apart by the bin it comes from");
        CheckFileThatIsNoMedia();
        Console.WriteLine("  ok: A file that is no media tells why, and a cancelled wait ends");
        CheckRunningCapture();
        Console.WriteLine("  ok: A running capture that breaks tells of it once");
        Console.WriteLine("Pipeline failure smoke checks passed.");
    }

    private static void CheckFailedStart()
    {
        using var pipeline = (Pipeline)Global.ParseLaunch($"filesrc name=file location=\"{Missing}\" ! fakesink");
        var failures = new List<GstFailure>();

        void Add(GstFailure failure)
        {
            lock (failures)
                failures.Add(failure);
        }

        using var bus = new GstBusWatcher(pipeline.GetBus(), GstFailure.Types, message => Add(GstFailure.From(message)),
            "failure check", NullLogger.Instance);

        Require(pipeline.SetState(State.Playing) == StateChangeReturn.Failure, "A missing file does not start");
        bus.Drain(Add);
        pipeline.SetState(State.Null);

        // The base class of the source adds a second one, which says nothing
        Require(failures.Count > 0 && failures[0].IsError &&
                failures[0].Source.EndsWith(":file", StringComparison.Ordinal) &&
                failures[0].Debug?.Contains(Missing, StringComparison.Ordinal) == true,
            $"The reason is told first: {string.Join("; ", failures)}");
    }

    private static void CheckBinOfFailure()
    {
        using var pipeline = Pipeline.New("bins");
        using var bin = Bin.New("microphone");
        using var chain = Global.ParseBinFromDescription($"filesrc location=\"{Missing}\" ! fakesink", false);
        bin.Add(chain);
        pipeline.Add(bin);
        using var bus = pipeline.GetBus();

        Require(pipeline.SetState(State.Playing) == StateChangeReturn.Failure, "A missing file does not start");

        using (var message = bus.PopFiltered(MessageType.Error))
        {
            var failure = GstFailure.From(message!);
            Require(failure.IsFromBin("microphone") && !failure.IsFromBin("phone") && !failure.IsFromBin("other"),
                $"The bin of a failure is known: {failure}");
        }

        pipeline.SetState(State.Null);
    }

    private static void CheckFileThatIsNoMedia()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flowrate-no-media-{Guid.NewGuid():N}.bin");
        File.WriteAllText(path, "nothing to play here, only words");

        try
        {
            try
            {
                FileAudioSource.PrepareAsync(path).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                Require(false, "A text is not decoded");
            }
            catch (GstPipelineException exception)
            {
                Require(exception.Failure != null, $"The decoding tells why: {exception.Message}");
            }

            GstFailure? failure = null;
            Require(VideoFileProbe.Probe(path, onFailure: told => failure = told) == null && failure != null,
                "The probe tells why");
        }
        finally
        {
            File.Delete(path);
        }

        using var pipeline = (Pipeline)Global.ParseLaunch("fakesrc is-live=true ! fakesink");
        using var bus = pipeline.GetBus();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        Require(bus.WaitFor(MessageType.Eos, CancellationToken.None, timeout: TimeSpan.FromMilliseconds(150)) == default,
            "A wait ends with its timeout");

        try
        {
            bus.WaitFor(MessageType.Eos, cancellation.Token);
            Require(false, "A cancelled wait throws");
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
    }

    private static void CheckRunningCapture()
    {
        using var capture = GstScreenCapture.Create(new TestPatternVideoInput(), new ScreenShareSettings(),
            VideoCodec.H264, "failure_check", NullLogger.Instance);
        Require(capture != null, "The capture of the test pattern is made");

        using var picture = new ManualResetEventSlim();
        using var failed = new ManualResetEventSlim();
        var failures = 0;
        capture!.EncodedFrameReady += _ => picture.Set();
        capture.Failed += _ =>
        {
            Interlocked.Increment(ref failures);
            failed.Set();
        };
        Require(capture.Start() && picture.Wait(TimeSpan.FromSeconds(10)), "The capture runs");

        // The source has nowhere to send its pictures any more, which is an error of its own
        var branch = (ScreenEncodingBranch.Result)typeof(GstScreenCapture)
            .GetField("_branch", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(capture)!;
        using (var input = branch.Bin.GetStaticPad("sink")!)
        using (var output = input.GetPeer()!)
            Require(output.Unlink(input), "The source is cut off");

        Require(failed.Wait(TimeSpan.FromSeconds(10)), "The failure is told");
        Thread.Sleep(300);
        Require(failures == 1, $"The failure is told once, not {failures} times");
    }

    private static void Require(bool condition, string what)
    {
        if (!condition)
            throw new InvalidOperationException($"Failed: {what}");
    }
}
