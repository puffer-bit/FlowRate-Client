using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Client.LibWebRTC.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Xunit;

namespace Client.Application.Tests;

public class VoiceAudioReceivingTests
{
    /// <summary>A peer that only remembers what it was asked and lets the test call its listener.</summary>
    internal sealed class FakePeer : IMediaPeer
    {
        public IMediaPeerListener Listener { get; set; } = null!;
        public List<bool> Receiving { get; } = [];
        public List<string> Offers { get; } = [];

        public void Negotiate(string offer, IReadOnlyList<SendSection> sends) => Offers.Add(offer);
        public void Offer(IReadOnlyList<SendSection> sends) { }
        public void Answer(string answer) { }
        public void SetMicrophoneEnabled(bool isEnabled) { }

        public bool SetMicrophone(AudioInput input, NoiseSuppressionLevel noiseSuppression, bool isEchoCancellationEnabled,
            bool isAutoGainControlEnabled) => true;

        public void SetMicrophoneVolume(double volume) { }
        public void SetVoiceGate(VoiceGateOptions? voiceGate) { }
        public void SetVolume(string mid, double volume) { }
        public List<(string Mid, int MinDelayMs)> Buffers { get; } = [];
        public void SetJitterBuffer(string mid, int minDelayMs) => Buffers.Add((mid, minDelayMs));
        public void RequestStats(bool isDetailed) { }

        public bool SetVoiceReceiving(bool isReceiving)
        {
            Receiving.Add(isReceiving);
            return true;
        }

        public void Dispose() { }
    }

    internal static InboundTrack Inbound(string id, int userId, MediaSourceType source) => new()
    {
        Id = id, UserId = userId, SSRC = (uint)userId * 10 + (uint)source, SourceType = source, MediaType = MediaType.Audio,
        MimeType = "audio/opus", PayloadType = 100, ClockRate = 48000, Channels = 2
    };

    internal static readonly TransportParameters Parameters = new("127.0.0.1", 9,
        new DtlsParameters("auto", [new DtlsFingerprint("sha-256", "00:01")]), new IceParameters("u", "p", []));

    [Fact]
    public void VoicesAndScreenSounds_GoOutApartAsTheOnesOfTheirUsers_AndOnlyWhileAskedFor()
    {
        var peer = new FakePeer();
        using var transport = new LibWebRTCTransport(7, listener =>
        {
            peer.Listener = listener;
            return peer;
        }, NullLogger<LibWebRTCTransport>.Instance);
        var received = new List<(int UserId, short First, int Rate, int Channels)>();
        var screens = new List<(int UserId, short First, int Rate, int Channels)>();
        transport.AudioReceived += (userId, samples, rate, channels) => received.Add((userId, samples[0], rate, channels));
        transport.ScreenAudioReceived += (userId, samples, rate, channels) => screens.Add((userId, samples[0], rate, channels));

        // Asked before the peer exists: the peer is told as soon as it is made
        Assert.True(transport.SetAudioReceiving(true));
        transport.RegisterInbound(Inbound("voice", 5, MediaSourceType.Microphone), 1);
        transport.RegisterInbound(Inbound("screen-sound", 6, MediaSourceType.Screen), 1);
        Assert.True(transport.Connect(Parameters));
        Assert.Equal([true], peer.Receiving);

        var mids = peer.Offers.Last().Split('\n').Where(line => line.StartsWith("a=mid:"))
            .Select(line => line["a=mid:".Length..].Trim()).ToList();
        Assert.Equal(2, mids.Count);

        peer.Listener.OnVoiceAudio(mids[0], [7, 8], 48000, 1);
        // The sound of a screen goes apart from the voices, and a section nobody holds is nobody's
        peer.Listener.OnVoiceAudio(mids[1], [9, 9], 48000, 2);
        peer.Listener.OnVoiceAudio("99", [1], 48000, 1);

        Assert.Equal([(5, (short)7, 48000, 1)], received);
        Assert.Equal([(6, (short)9, 48000, 2)], screens);

        Assert.True(transport.SetAudioReceiving(false));
        peer.Listener.OnVoiceAudio(mids[0], [7, 8], 48000, 1);
        peer.Listener.OnVoiceAudio(mids[1], [9, 9], 48000, 2);

        Assert.Single(received);
        Assert.Single(screens);
        Assert.Equal([true, false], peer.Receiving);
    }
}
