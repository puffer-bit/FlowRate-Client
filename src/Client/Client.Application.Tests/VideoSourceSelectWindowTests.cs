using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Client.Application.Ports.Repositories;
using Client.Application.Ports;
using Client.Core.Settings;
using Client.Core.Media;
using Client.ViewModels.Sessions.Hybrid;
using Xunit;

namespace Client.Application.Tests;

[Collection("Media mode")]
public sealed class VideoSourceSelectWindowTests
{
    [Fact]
    public async Task CameraSelectionReturnsCameraInputWithoutAudioAndRequiresADevice()
    {
        var vm = new VideoSourceSelectWindowVM(VideoSourceSelectOptions.ForCamera(new ScreenShareSettings(),
            new DismissedPrompts(), [new("first", "First camera"), new("second", "Second camera")], "second"));
        Assert.True(vm.IsCameraMode);
        Assert.False(vm.ListsScreens);
        Assert.False(vm.Audio.HasAudioToggle);
        Assert.False(vm.Audio.HasAudioApps);
        Assert.Equal("second", vm.SelectedCamera!.Id);
        ScreenShareRequest? request = null;
        using var handler = vm.CloseWindow.RegisterHandler(context =>
        {
            request = context.Input;
            context.SetOutput(ReactiveUI.Primitives.RxVoid.Default);
        });
        await vm.GoLive.Execute().ToTask();
        Assert.Equal(new CameraVideoInput("second"), request!.Input);
        Assert.Null(request.AudioInput);
        Assert.False(request.Settings.IsAudioEnabled);
        vm.SelectedCamera = null;
        Assert.False(await vm.GoLive.CanExecute.FirstAsync());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, null)]
    public async Task TheAnswerCarriesWhetherViewersMayDrawOnlyWhereThatIsAsked(bool? saved, bool? expected)
    {
        var vm = new VideoSourceSelectWindowVM(VideoSourceSelectOptions.ForCamera(new ScreenShareSettings(),
            new DismissedPrompts(), [new("first", "First camera")], null) with { CanViewersDraw = saved });
        Assert.Equal(saved != null, vm.HasViewersDrawing);
        Assert.Equal(saved == true, vm.CanViewersDraw);
        ScreenShareRequest? request = null;
        using var handler = vm.CloseWindow.RegisterHandler(context =>
        {
            request = context.Input;
            context.SetOutput(ReactiveUI.Primitives.RxVoid.Default);
        });

        vm.CanViewersDraw = !vm.CanViewersDraw;
        await vm.GoLive.Execute().ToTask();

        Assert.Equal(expected, request!.CanViewersDraw);
    }

    [Fact]
    public void QualitySelectionsUpdateTheShareSettingsAndAutomaticBitrate()
    {
        var vm = Create(new ScreenShareSettings { MaxHeight = 480, Framerate = 15 });
        var originalLabel = vm.AutoBitrateLabel;

        vm.SelectedResolution = vm.Resolutions.Single(option => option.Value == 1080);
        vm.SelectedFramerate = vm.Framerates.Single(option => option.Value == 60);

        Assert.Equal(1080, vm.Settings.MaxHeight);
        Assert.Equal(60, vm.Settings.Framerate);
        Assert.Single(vm.Resolutions, option => option.IsSelected);
        Assert.Single(vm.Framerates, option => option.IsSelected);
        Assert.NotEqual(originalLabel, vm.AutoBitrateLabel);
    }

    [Fact]
    public void ScreensOfferLargeAndNativeHeightsWhileCamerasStopAt1080()
    {
        var screen = Create(new ScreenShareSettings { MaxHeight = ScreenShareSettings.NativeHeight });
        var camera = new VideoSourceSelectWindowVM(VideoSourceSelectOptions.ForCamera(
            new ScreenShareSettings { MaxHeight = 2160 }, new DismissedPrompts(), [new("first", "First camera")], null));

        Assert.Equal([480, 720, 1080, 1440, 2160, ScreenShareSettings.NativeHeight],
            screen.Resolutions.Select(option => option.Value));
        Assert.Equal(ScreenShareSettings.NativeHeight, screen.Settings.MaxHeight);
        Assert.True(screen.Resolutions.Single(option => option.Value == 2160).IsDemanding);
        Assert.False(screen.Resolutions.Single(option => option.Value == 1440).IsDemanding);

        Assert.Equal([480, 720, 1080], camera.Resolutions.Select(option => option.Value));
        Assert.Equal(ScreenShareSettings.DefaultMaxHeight, camera.Settings.MaxHeight);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("999999", 999999)]
    [InlineData("", null)]
    [InlineData("invalid", null)]
    public void QualityChangesPreserveCustomBitrateAndInvalidInputUsesAutomatic(string input, int? expected)
    {
        var vm = Create(new ScreenShareSettings { BitrateKbps = 1000 });
        vm.CustomBitrate = input;

        vm.SelectedResolution = vm.Resolutions.Single(option => option.Value == 720);
        vm.SelectedFramerate = vm.Framerates.Single(option => option.Value == 120);

        Assert.True(vm.IsCustomBitrate);
        Assert.Equal(input, vm.CustomBitrate);
        Assert.Equal(expected, vm.Settings.BitrateKbps);
        Assert.Equal(720, vm.Settings.MaxHeight);
        Assert.Equal(120, vm.Settings.Framerate);
    }

    [Theory]
    [InlineData(null, "vaav1enc", "25000", true)]
    [InlineData("vaav1enc", "vaav1enc", "0", true)]
    [InlineData("missing", "vaav1enc", "25000", true)]
    [InlineData("qsvav1enc", "vaav1enc", "25000", false)]
    [InlineData("svtav1enc", "svtav1enc", "25000", true)]
    [InlineData("vaav1enc", "vaav1enc", "invalid", false)]
    [InlineData("vaav1enc", "vaav1enc", "999999999", false)]
    public void BitrateOverrideFollowsTheEffectiveEncoderAndRuntimeValidation(
        string? preferred, string configured, string value, bool expected)
    {
        IMediaCapabilities capabilities = new Capabilities();
        var settings = new VideoSettings
        {
            Av1Encoder = preferred, CodecOverrides = [new(configured, "bitrate", value)]
        };
        Assert.Equal(expected, capabilities.GetScreenShareBitrateOverride(VideoCodec.AV1, settings) != null);
        Assert.Null(capabilities.GetScreenShareBitrateOverride(VideoCodec.H264, settings));
        Assert.Null(capabilities.GetScreenShareBitrateOverride(VideoCodec.VP8, settings));
        Assert.Null(capabilities.GetScreenShareBitrateOverride(VideoCodec.AV1,
            settings with { CodecOverrides = [new(configured, "max-bitrate", "25000")] }));
    }

    [Theory]
    [InlineData(VideoCodec.H264, "openh264enc", "bitrate")]
    [InlineData(VideoCodec.AV1, "svtav1enc", "target-bitrate")]
    [InlineData(VideoCodec.VP8, "vp8enc", "target-bitrate")]
    [InlineData(VideoCodec.VP9, "vp9enc", "target-bitrate")]
    public void BitrateOverrideAppliesToEveryCodecIncludingSoftware(VideoCodec codec, string factory, string property)
    {
        IMediaCapabilities capabilities = new Capabilities();
        var settings = new VideoSettings { Encoder = factory, Av1Encoder = factory, Vp8Encoder = factory,
            Vp9Encoder = factory, CodecOverrides = [new(factory, property, "25000")] };
        Assert.Equal(new CodecPropertyOverride(factory, property, "25000"),
            capabilities.GetScreenShareBitrateOverride(codec, settings));
        Assert.Null(capabilities.GetScreenShareBitrateOverride(codec,
            settings with { CodecOverrides = [new(factory, property, "invalid")] }));
    }

    [Fact]
    public async Task EncoderOverrideDisablesBitrateCommandsAndPreservesStreamPreferences()
    {
        var previous = VideoSettings.Current;
        try
        {
            VideoSettings.Apply(new VideoSettings
            {
                Av1Encoder = "vaav1enc", CodecOverrides = [new("vaav1enc", "bitrate", "25000")]
            });
            var settings = new ScreenShareSettings { BitrateKbps = 1000 };
            var vm = new VideoSourceSelectWindowVM(VideoSourceSelectOptions.ForScreen(settings, new DismissedPrompts()) with
                { MediaCapabilities = new Capabilities(), SessionCodec = VideoCodec.AV1 });
            Assert.True(vm.Codec.IsBitrateOverridden);
            Assert.Contains("vaav1enc", vm.Codec.EncoderBitrateWarning);
            Assert.False(await vm.SelectAutoBitrateCommand.CanExecute.FirstAsync().ToTask());
            Assert.False(await vm.SelectCustomBitrateCommand.CanExecute.FirstAsync().ToTask());
            vm.SelectedResolution = vm.Resolutions.Single(option => option.Value == 720);
            Assert.Equal(720, vm.Settings.MaxHeight);
            Assert.Equal(1000, vm.Settings.BitrateKbps);

            VideoSettings.Apply(new VideoSettings());
            vm = new VideoSourceSelectWindowVM(VideoSourceSelectOptions.ForScreen(settings, new DismissedPrompts()) with
                { MediaCapabilities = new Capabilities(), SessionCodec = VideoCodec.AV1 });
            Assert.False(vm.Codec.IsBitrateOverridden);
            Assert.Null(vm.Codec.EncoderBitrateWarning);
            Assert.True(await vm.SelectAutoBitrateCommand.CanExecute.FirstAsync().ToTask());
            Assert.True(await vm.SelectCustomBitrateCommand.CanExecute.FirstAsync().ToTask());
            Assert.Equal(1000, vm.Settings.BitrateKbps);
        }
        finally { VideoSettings.Apply(previous); }
    }

    private static VideoSourceSelectWindowVM CreateWithCodecs(ScreenShareSettings settings, VideoInput? shared = null,
        Func<VideoCodec, int>? cannotDecode = null) =>
        new(VideoSourceSelectOptions.ForScreen(settings, new DismissedPrompts()) with
        {
            SharedInput = shared, MediaCapabilities = new Capabilities(), CanChooseCodec = true, CountCannotDecode = cannotDecode
        });

    private static void Pick(VideoSourceSelectWindowVM vm, VideoCodec codec) =>
        vm.Codec.Codecs.Single(option => option.Codec == codec).SelectCommand.Execute().Subscribe();

    private static VideoSourceSelectWindowVM CreateWithHardware(ScreenShareSettings settings, params EncoderRun[] runs) =>
        new(VideoSourceSelectOptions.ForScreen(settings, new DismissedPrompts()) with
        {
            MediaCapabilities = new Capabilities { H264Encoder = "vah264enc" }, CanChooseCodec = true, EncoderRuns = runs
        });

    [Fact]
    public void ThePickedCodecIsSent_AndTellsWhoCannotPlayIt()
    {
        var vm = CreateWithCodecs(new ScreenShareSettings { Codec = VideoCodec.H264 },
            cannotDecode: codec => codec == VideoCodec.AV1 ? 2 : 0);

        Assert.Equal([VideoCodec.H264, VideoCodec.AV1], vm.Codec.Codecs.Select(option => option.Codec));
        Assert.Equal(VideoCodec.H264, vm.Settings.Codec);
        Assert.True(vm.Settings.IsRtxEnabled);
        Assert.Null(vm.Codec.AudienceNote);

        Pick(vm, VideoCodec.AV1);
        vm.Codec.IsRtxEnabled = false;

        Assert.Equal(VideoCodec.AV1, vm.Settings.Codec);
        Assert.Equal(VideoCodec.AV1, vm.Codec.Codecs.Single(option => option.IsSelected).Codec);
        Assert.False(vm.Settings.IsRtxEnabled);
        Assert.Contains("2", vm.Codec.AudienceNote);
        // Nothing runs, so nothing starts again
        Assert.False(vm.Codec.IsRestartingShare);
    }

    [Fact]
    public void TheRecommendedCodecIsSelectedOnlyUntilTheUserPicksOne()
    {
        var vm = CreateWithHardware(new ScreenShareSettings { Framerate = 60 });
        Assert.Equal(VideoCodec.H264, vm.Settings.Codec);

        vm.SelectedFramerate = vm.Framerates.Single(option => option.Value == 120);
        Assert.Equal(VideoCodec.AV1, vm.Codec.Codecs.Single(option => option.IsRecommended).Codec);
        Assert.Equal(VideoCodec.AV1, vm.Settings.Codec);

        Pick(vm, VideoCodec.H264);
        vm.SelectedFramerate = vm.Framerates.Single(option => option.Value == 60);
        vm.SelectedFramerate = vm.Framerates.Single(option => option.Value == 120);
        Assert.Equal(VideoCodec.AV1, vm.Codec.Codecs.Single(option => option.IsRecommended).Codec);
        Assert.Equal(VideoCodec.H264, vm.Settings.Codec);

        // Nor is one saved before replaced
        vm = CreateWithHardware(new ScreenShareSettings { Framerate = 120, Codec = VideoCodec.H264 });
        Assert.Equal(VideoCodec.H264, vm.Settings.Codec);
    }

    [Fact]
    public void TheAutomaticBitrateFollowsThePickedCodec()
    {
        var vm = CreateWithCodecs(new ScreenShareSettings { Codec = VideoCodec.H264 });
        var label = vm.AutoBitrateLabel;

        Pick(vm, VideoCodec.AV1);
        Assert.NotEqual(label, vm.AutoBitrateLabel);

        Pick(vm, VideoCodec.H264);
        Assert.Equal(label, vm.AutoBitrateLabel);
    }

    [Fact]
    public void AnEncoderThatFellBehindIsTold_AndTheOtherCodecRecommended()
    {
        var vm = CreateWithHardware(new ScreenShareSettings { MaxHeight = 1440, Framerate = 120 },
            new EncoderRun("vaav1enc", 1440, 120, 0.23));

        Assert.Equal(VideoCodec.H264, vm.Codec.Codecs.Single(option => option.IsRecommended).Codec);
        Assert.Contains("23", vm.Codec.Codecs.Single(option => option.Codec == VideoCodec.AV1).Details);
    }

    [Fact]
    public void AServerWithoutTheChoiceLeavesTheSavedCodec()
    {
        var vm = new VideoSourceSelectWindowVM(VideoSourceSelectOptions.ForScreen(new ScreenShareSettings { Framerate = 120 },
            new DismissedPrompts()) with { MediaCapabilities = new Capabilities() });
        Assert.Null(vm.Settings.Codec);
    }

    [Fact]
    public void OnlyAnotherCodecOrResendingRestartsTheRunningShare()
    {
        var vm = CreateWithCodecs(new ScreenShareSettings(), new MonitorVideoInput(1));
        Assert.False(vm.Codec.IsRestartingShare);

        // What automatic comes to already
        Pick(vm, VideoCodec.H264);
        Assert.False(vm.Codec.IsRestartingShare);
        vm.Codec.IsRtxEnabled = false;
        Assert.True(vm.Codec.IsRestartingShare);
        vm.Codec.IsRtxEnabled = true;
        Pick(vm, VideoCodec.AV1);
        Assert.True(vm.Codec.IsRestartingShare);
    }

    [Fact]
    public async Task ACodecWhoseEncoderIsOffHoldsTheStartUntilAnotherIsPicked()
    {
        var previous = VideoSettings.Current;
        try
        {
            VideoSettings.Apply(new VideoSettings { Camera = new VideoSettings { Encoder = VideoSettings.Off } });
            var vm = new VideoSourceSelectWindowVM(VideoSourceSelectOptions.ForCamera(
                new ScreenShareSettings { Codec = VideoCodec.H264 }, new DismissedPrompts(), [new("first", "First camera")], null) with
            {
                MediaCapabilities = new Capabilities(), CanChooseCodec = true
            });

            Assert.NotNull(vm.Codec.CodecBlockText);
            Assert.False(await vm.GoLive.CanExecute.FirstAsync());

            Pick(vm, VideoCodec.VP8);
            Assert.Null(vm.Codec.CodecBlockText);
            Assert.True(await vm.GoLive.CanExecute.FirstAsync());
        }
        finally { VideoSettings.Apply(previous); }
    }

    [Fact]
    public void TheFirstCustomBitrateComesFromTheRecommendedCodec()
    {
        var vm = CreateWithHardware(new ScreenShareSettings { Framerate = 120 });

        Assert.Equal(VideoCodec.AV1, vm.Settings.Codec);
        Assert.Equal(vm.Settings.RecommendedBitrateKbps.ToString(System.Globalization.CultureInfo.InvariantCulture),
            vm.CustomBitrate);
    }

    [Fact]
    public void ARunningShareKeepsItsCodecWhateverIsRecommended()
    {
        var codec = new CodecChoiceVM(VideoSourceSelectOptions.ForScreen(new ScreenShareSettings(), new DismissedPrompts()) with
        {
            MediaCapabilities = new Capabilities { H264Encoder = "vah264enc" }, CanChooseCodec = true
        }, new ScreenShareSettings(), isChangingShare: true);

        codec.UpdateAdvice(1080, 120);

        Assert.Equal(VideoCodec.AV1, codec.Codecs.Single(option => option.IsRecommended).Codec);
        Assert.Equal(VideoCodec.H264, codec.SentCodec);
    }

    [Fact]
    public async Task RefreshedSourcesKeepTheirRowsAndTheChoice()
    {
        var provider = new ScreenSources { Windows = [new("One", 1), new("Two", 2)] };
        var sources = new ScreenSourcesVM(provider, null);
        sources.Load();
        var two = sources.Windows[1];
        sources.SelectedWindow = two;

        provider.Windows = [new("New", 3), new("Two renamed", 2)];
        await sources.RefreshAsync();

        Assert.Equal(["New", "Two renamed"], sources.Windows.Select(item => item.Title));
        Assert.Same(two, sources.Windows[1]);
        Assert.Same(two, sources.SelectedWindow);
        Assert.Equal(new WindowVideoInput(2), sources.SelectedInput);

        provider.Windows = [new("New", 3)];
        await sources.RefreshAsync();

        Assert.Null(sources.SelectedWindow);
        Assert.Null(sources.SelectedInput);
    }

    [Fact]
    public void TheRunningShareIsOfferedAgain()
    {
        var provider = new ScreenSources { Windows = [new("One", 1)], Monitors = [new("Left", 10), new("Right", 11)] };
        var sources = new ScreenSourcesVM(provider, new MonitorVideoInput(11));

        sources.Load();

        Assert.True(sources.IsMonitorsMode);
        Assert.Equal(new MonitorVideoInput(11), sources.SelectedInput);
    }

    [Fact]
    public void AMonitorSharesAllButOurOwnSound_AndOurOwnWindowNone()
    {
        var audio = new AudioChoiceVM(new ScreenShareSettings { IsAudioEnabled = true }, canShareAudio: true,
            isCameraMode: false, listsScreens: true, screenCastClient: null, audioApps: null);
        var ownProcessId = (uint)Environment.ProcessId;

        Assert.True(audio.HasAudioToggle);
        Assert.False(audio.HasAudioApps);

        audio.IsMonitorsMode = true;
        Assert.Equal(new ProcessLoopbackAudioInput(ownProcessId, IsExcluded: true), audio.CreateInput(null));
        var monitorHint = audio.AudioHint;

        audio.IsMonitorsMode = false;
        Assert.NotEqual(monitorHint, audio.AudioHint);
        Assert.Null(audio.CreateInput(new ScreenSource("Us", 1, ownProcessId)));
        Assert.Equal(new ProcessLoopbackAudioInput(42, IsExcluded: false), audio.CreateInput(new ScreenSource("Game", 2, 42)));

        audio.IsAudioEnabled = false;
        Assert.Null(audio.AudioHint);
        Assert.Null(audio.CreateInput(new ScreenSource("Game", 2, 42)));
    }

    private sealed class ScreenSources : IScreenSourceProvider
    {
        public IReadOnlyList<ScreenSource> Windows { get; set; } = [];
        public IReadOnlyList<ScreenSource> Monitors { get; set; } = [];
        public IReadOnlyList<ScreenSource> GetWindows() => Windows;
        public IReadOnlyList<ScreenSource> GetMonitors() => Monitors;
    }

    private sealed class Capabilities : IMediaCapabilities
    {
        public bool HasHardwareScreenShareEncoder => true;
        public IReadOnlyList<string> ScreenShareDecoders => [];
        public IReadOnlyList<string> ScreenShareAv1Decoders => [];
        public string H264Encoder { get; init; } = "openh264enc";
        public IReadOnlyList<string> ScreenShareEncoders => [H264Encoder];
        public IReadOnlyList<string> ScreenShareAv1Encoders => ["vaav1enc", "qsvav1enc", "svtav1enc"];
        public IReadOnlyList<string> GetScreenShareEncoders(VideoCodec codec) => codec switch
        {
            VideoCodec.H264 => ScreenShareEncoders,
            VideoCodec.AV1 => ScreenShareAv1Encoders,
            VideoCodec.VP8 => ["vp8enc"],
            VideoCodec.VP9 => ["vp9enc"],
            _ => []
        };
        public bool CanCaptureScreenAudio => false;
        public IReadOnlyList<CodecParameter> GetCodecParameters(string factory) =>
            [new("bitrate", "Bitrate", "0", "integer", "0", "2048000"),
                new("target-bitrate", "Target bitrate", "0", "integer", "0", "2048000")];
    }

    private static VideoSourceSelectWindowVM Create(ScreenShareSettings settings) =>
        new(VideoSourceSelectOptions.ForScreen(settings, new DismissedPrompts()));

    private sealed class DismissedPrompts : IDismissedPromptsRepository
    {
        public Task<bool> IsDismissedAsync(string promptKey) => Task.FromResult(false);
        public Task SetAsync(string promptKey, bool isDismissed) => Task.CompletedTask;
    }
}
