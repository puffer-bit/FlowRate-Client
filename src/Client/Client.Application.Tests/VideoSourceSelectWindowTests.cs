using Client.Application.Ports.Repositories;
using Client.Application.Ports;
using Client.Core.Settings;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Client.Core.Media;
using Client.ViewModels.Sessions.Hybrid;
using Xunit;

namespace Client.Application.Tests;

[Collection("Media mode")]
public class VideoSourceSelectWindowTests
{
    [Fact]
    public async Task CameraSelectionReturnsCameraInputWithoutAudioAndRequiresADevice()
    {
        var vm = new VideoSourceSelectWindowVM(null, null, null, false, new ScreenShareSettings(),
            new DismissedPrompts(), cameras: [new("first", "First camera"), new("second", "Second camera")],
            selectedCameraId: "second");
        Assert.True(vm.IsCameraMode);
        Assert.False(vm.ListsScreens);
        Assert.False(vm.HasAudioToggle);
        Assert.False(vm.HasAudioApps);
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
        var camera = new VideoSourceSelectWindowVM(null, null, null, false,
            new ScreenShareSettings { MaxHeight = 2160 }, new DismissedPrompts(), cameras: [new("first", "First camera")]);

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
            var vm = new VideoSourceSelectWindowVM(null, null, null, false, settings,
                new DismissedPrompts(), mediaCapabilities: new Capabilities(), codec: VideoCodec.AV1);
            Assert.True(vm.IsBitrateOverridden);
            Assert.Contains("vaav1enc", vm.EncoderBitrateWarning);
            Assert.False(await vm.SelectAutoBitrateCommand.CanExecute.FirstAsync().ToTask());
            Assert.False(await vm.SelectCustomBitrateCommand.CanExecute.FirstAsync().ToTask());
            vm.SelectedResolution = vm.Resolutions.Single(option => option.Value == 720);
            Assert.Equal(720, vm.Settings.MaxHeight);
            Assert.Equal(1000, vm.Settings.BitrateKbps);

            VideoSettings.Apply(new VideoSettings());
            vm = new VideoSourceSelectWindowVM(null, null, null, false, settings,
                new DismissedPrompts(), mediaCapabilities: new Capabilities(), codec: VideoCodec.AV1);
            Assert.False(vm.IsBitrateOverridden);
            Assert.Null(vm.EncoderBitrateWarning);
            Assert.True(await vm.SelectAutoBitrateCommand.CanExecute.FirstAsync().ToTask());
            Assert.True(await vm.SelectCustomBitrateCommand.CanExecute.FirstAsync().ToTask());
            Assert.Equal(1000, vm.Settings.BitrateKbps);
        }
        finally { VideoSettings.Apply(previous); }
    }

    private static VideoSourceSelectWindowVM CreateWithCodecs(ScreenShareSettings settings, VideoInput? shared = null,
        Func<VideoCodec, int>? cannotDecode = null) =>
        new(null, null, null, false, settings, new DismissedPrompts(), shared, new Capabilities(), VideoCodec.H264,
            canChooseCodec: true, countCannotDecode: cannotDecode);

    private static void Pick(VideoSourceSelectWindowVM vm, VideoCodec codec) =>
        vm.Codecs.Single(option => option.Codec == codec).SelectCommand.Execute().Subscribe();

    private static VideoSourceSelectWindowVM CreateWithHardware(ScreenShareSettings settings, params EncoderRun[] runs) =>
        new(null, null, null, false, settings, new DismissedPrompts(), null, new Capabilities { H264Encoder = "vah264enc" },
            VideoCodec.H264, canChooseCodec: true, encoderRuns: runs);

    [Fact]
    public void ThePickedCodecIsSent_AndTellsWhoCannotPlayIt()
    {
        var vm = CreateWithCodecs(new ScreenShareSettings { Codec = VideoCodec.H264 },
            cannotDecode: codec => codec == VideoCodec.AV1 ? 2 : 0);

        Assert.Equal([VideoCodec.H264, VideoCodec.AV1], vm.Codecs.Select(option => option.Codec));
        Assert.Equal(VideoCodec.H264, vm.Settings.Codec);
        Assert.True(vm.Settings.IsRtxEnabled);
        Assert.Null(vm.AudienceNote);

        Pick(vm, VideoCodec.AV1);
        vm.IsRtxEnabled = false;

        Assert.Equal(VideoCodec.AV1, vm.Settings.Codec);
        Assert.Equal(VideoCodec.AV1, vm.Codecs.Single(option => option.IsSelected).Codec);
        Assert.False(vm.Settings.IsRtxEnabled);
        Assert.Contains("2", vm.AudienceNote);
        // Nothing runs, so nothing starts again
        Assert.False(vm.IsRestartingShare);
    }

    [Fact]
    public void TheRecommendedCodecIsSelectedOnlyUntilTheUserPicksOne()
    {
        var vm = CreateWithHardware(new ScreenShareSettings { Framerate = 60 });
        Assert.Equal(VideoCodec.H264, vm.Settings.Codec);

        vm.SelectedFramerate = vm.Framerates.Single(option => option.Value == 120);
        Assert.Equal(VideoCodec.AV1, vm.Codecs.Single(option => option.IsRecommended).Codec);
        Assert.Equal(VideoCodec.AV1, vm.Settings.Codec);

        Pick(vm, VideoCodec.H264);
        vm.SelectedFramerate = vm.Framerates.Single(option => option.Value == 60);
        vm.SelectedFramerate = vm.Framerates.Single(option => option.Value == 120);
        Assert.Equal(VideoCodec.AV1, vm.Codecs.Single(option => option.IsRecommended).Codec);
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

        Assert.Equal(VideoCodec.H264, vm.Codecs.Single(option => option.IsRecommended).Codec);
        Assert.Contains("23", vm.Codecs.Single(option => option.Codec == VideoCodec.AV1).Details);
        Assert.NotNull(vm.AdviceText);
    }

    [Fact]
    public void AServerWithoutTheChoiceLeavesTheSavedCodec()
    {
        var vm = new VideoSourceSelectWindowVM(null, null, null, false, new ScreenShareSettings { Framerate = 120 },
            new DismissedPrompts(), mediaCapabilities: new Capabilities());
        Assert.Null(vm.Settings.Codec);
    }

    [Fact]
    public void OnlyAnotherCodecOrResendingRestartsTheRunningShare()
    {
        var vm = CreateWithCodecs(new ScreenShareSettings(), new MonitorVideoInput(1));
        Assert.False(vm.IsRestartingShare);

        // What automatic comes to already
        Pick(vm, VideoCodec.H264);
        Assert.False(vm.IsRestartingShare);
        vm.IsRtxEnabled = false;
        Assert.True(vm.IsRestartingShare);
        vm.IsRtxEnabled = true;
        Pick(vm, VideoCodec.AV1);
        Assert.True(vm.IsRestartingShare);
    }

    [Fact]
    public async Task ACodecWhoseEncoderIsOffHoldsTheStartUntilAnotherIsPicked()
    {
        var previous = VideoSettings.Current;
        try
        {
            VideoSettings.Apply(new VideoSettings { Camera = new VideoSettings { Encoder = VideoSettings.Off } });
            var vm = new VideoSourceSelectWindowVM(null, null, null, false, new ScreenShareSettings { Codec = VideoCodec.H264 },
                new DismissedPrompts(), mediaCapabilities: new Capabilities(), codec: VideoCodec.H264,
                cameras: [new("first", "First camera")], canChooseCodec: true);

            Assert.NotNull(vm.CodecBlockText);
            Assert.False(await vm.GoLive.CanExecute.FirstAsync());

            Pick(vm, VideoCodec.VP8);
            Assert.Null(vm.CodecBlockText);
            Assert.True(await vm.GoLive.CanExecute.FirstAsync());
        }
        finally { VideoSettings.Apply(previous); }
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
        new(null, null, null, false, settings, new DismissedPrompts());

    private sealed class DismissedPrompts : IDismissedPromptsRepository
    {
        public Task<bool> IsDismissedAsync(string promptKey) => Task.FromResult(false);
        public Task SetAsync(string promptKey, bool isDismissed) => Task.CompletedTask;
    }
}
