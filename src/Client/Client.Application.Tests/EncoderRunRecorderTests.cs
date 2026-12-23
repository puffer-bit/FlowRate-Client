using Client.Application.Media;
using Client.Application.Ports.Repositories;
using Client.Core.Media;
using Shared.Models.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class EncoderRunRecorderTests
{
    private const string Encoder = "vah264enc";
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(1);

    private sealed class Runs : IEncoderRunsRepository
    {
        public List<EncoderRun> Saved { get; } = [];
        public bool Fails { get; init; }

        public Task<IReadOnlyList<EncoderRun>> GetAsync() =>
            Fails ? throw new InvalidOperationException() : Task.FromResult<IReadOnlyList<EncoderRun>>(Saved.ToList());

        public Task SaveAsync(EncoderRun run)
        {
            if (Fails)
                throw new InvalidOperationException();
            Saved.Add(run);
            return Task.CompletedTask;
        }
    }

    private static ScreenShareSettings Settings(int framerate = 60) => new() { Framerate = framerate, MaxHeight = 1080 };

    private static MediaPerfReport Report(int framerate, double missedShare, bool isOwnScreen = true) =>
        new("libwebrtc", Window, null,
        [
            new StreamPerf(1, MediaSourceType.Screen, isOwnScreen,
                // What the encoder was not ready for is the difference of the captured and the taken pictures
                Encoder: new EncoderPerf(Encoder, "", framerate, framerate * (1 - missedShare), framerate,
                    default, 0, 0, 0, 0, 0))
        ], new Dictionary<int, AudioReceivePerf>());

    // Past the settling and over the least that tells anything
    private static void Share(EncoderRunRecorder recorder, ScreenShareSettings settings, double missedShare, int seconds = 40)
    {
        for (var i = 0; i < seconds; i++)
            recorder.Add(Report(settings.Framerate, missedShare), settings);
    }

    [Fact]
    public async Task AFinishedShareIsKept()
    {
        var runs = new Runs();
        var recorder = new EncoderRunRecorder(runs);

        Share(recorder, Settings(), 0.1);
        recorder.Finish();

        var run = Assert.Single(await recorder.GetRunsAsync());
        Assert.Equal(Encoder, run.Encoder);
        Assert.Equal(60, run.Framerate);
        Assert.Equal(0.1, run.MissedShare, 3);
    }

    [Fact]
    public async Task TheRunningShareIsAmongTheRuns()
    {
        var runs = new Runs();
        var recorder = new EncoderRunRecorder(runs);

        Share(recorder, Settings(), 0);

        Assert.Single(await recorder.GetRunsAsync());
    }

    [Fact]
    public async Task AShortShareTellsNothing()
    {
        var runs = new Runs();
        var recorder = new EncoderRunRecorder(runs);

        Share(recorder, Settings(), 0, seconds: 10);
        recorder.Finish();

        Assert.Empty(await recorder.GetRunsAsync());
    }

    [Fact]
    public async Task ChangedSettingsStartAnotherRun()
    {
        var runs = new Runs();
        var recorder = new EncoderRunRecorder(runs);

        Share(recorder, Settings(60), 0);
        Share(recorder, Settings(120), 0);
        recorder.Finish();

        Assert.Equal([60, 120], (await recorder.GetRunsAsync()).Select(run => run.Framerate).Order());
    }

    [Fact]
    public async Task OnlyOurOwnScreenIsMeasured()
    {
        var runs = new Runs();
        var recorder = new EncoderRunRecorder(runs);
        var settings = Settings();

        for (var i = 0; i < 40; i++)
            recorder.Add(Report(60, 0, isOwnScreen: false), settings);
        recorder.Finish();

        Assert.Empty(await recorder.GetRunsAsync());
    }

    [Fact]
    public async Task AFailingStoreOnlyLeavesTheAdviceWithoutRuns()
    {
        var recorder = new EncoderRunRecorder(new Runs { Fails = true });

        Share(recorder, Settings(), 0);
        recorder.Finish();

        Assert.Empty(await recorder.GetRunsAsync());
    }
}
