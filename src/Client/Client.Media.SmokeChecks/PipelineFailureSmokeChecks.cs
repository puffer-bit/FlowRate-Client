using Client.GStreamer.Interop;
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

    private static void Require(bool condition, string what)
    {
        if (!condition)
            throw new InvalidOperationException($"Failed: {what}");
    }
}
