using Client.WebRTC.Sdp;
using Xunit;

namespace Client.Application.Tests;

public sealed class LocalOfferTests
{
    // The shape of an offer of libwebrtc: a section we receive in, a video one we add and an audio one we add
    private const string Offer =
        "v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\na=group:BUNDLE 0 1 2\r\n" +
        "m=audio 9 UDP/TLS/RTP/SAVPF 111\r\na=mid:0\r\na=recvonly\r\na=rtpmap:111 opus/48000/2\r\n" +
        "m=video 9 UDP/TLS/RTP/SAVPF 96 97 102 103 45 116 117\r\na=mid:1\r\na=sendonly\r\n" +
        "a=extmap:3 http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01\r\n" +
        "a=extmap:11 https://aomediacodec.github.io/av1-rtp-spec/#dependency-descriptor-rtp-header-extension\r\n" +
        "a=rtpmap:96 VP8/90000\r\na=rtcp-fb:96 nack\r\n" +
        "a=rtpmap:97 rtx/90000\r\na=fmtp:97 apt=96\r\n" +
        "a=rtpmap:102 H264/90000\r\na=fmtp:102 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f\r\n" +
        "a=rtpmap:103 rtx/90000\r\na=fmtp:103 apt=102\r\n" +
        "a=rtpmap:45 AV1/90000\r\n" +
        "a=rtpmap:116 red/90000\r\na=rtpmap:117 ulpfec/90000\r\n" +
        "a=ssrc-group:FID 1111 2222\r\na=ssrc:1111 cname:x\r\na=ssrc:2222 cname:x\r\n" +
        "m=audio 9 UDP/TLS/RTP/SAVPF 111 63 13\r\na=mid:2\r\na=sendonly\r\n" +
        "a=rtpmap:111 opus/48000/2\r\na=fmtp:111 minptime=10;useinbandfec=1\r\n" +
        "a=rtpmap:63 red/48000/2\r\na=rtpmap:13 CN/8000\r\na=ssrc:3333 cname:x\r\n";

    [Fact]
    public void ReadsSectionsInOrderWithTheirDirection()
    {
        var offer = LocalOffer.Parse(Offer);

        Assert.Equal(["0", "1", "2"], offer.Sections.Select(section => section.Mid));
        Assert.Equal(["recvonly", "sendonly", "sendonly"], offer.Sections.Select(section => section.Direction));
        Assert.Equal(["audio", "video", "audio"], offer.Sections.Select(section => section.Kind));
    }

    [Fact]
    public void VideoSectionMapsRtxByAptAndLeavesRepairCodecsOut()
    {
        var video = LocalOffer.Parse(Offer).Find("1")!;

        Assert.Equal(["video/VP8", "video/H264", "video/AV1"], video.Codecs.Select(codec => codec.MimeType));
        Assert.Equal(97, video.Codecs[0].RtxPayloadType);
        Assert.Equal(103, video.Codecs[1].RtxPayloadType);
        Assert.Equal(0, video.Codecs[2].RtxPayloadType);
        Assert.Contains("packetization-mode=1", video.FormatParametersOf(102));
        Assert.Equal(1111u, video.Ssrc);
        Assert.Equal(2222u, video.RtxSsrc);
        Assert.Equal(11, video.ExtensionId("https://aomediacodec.github.io/av1-rtp-spec/#dependency-descriptor-rtp-header-extension"));
        Assert.Equal(0, video.ExtensionId("urn:missing"));
    }

    [Fact]
    public void AudioSectionWithoutGroupTakesItsSingleSsrc()
    {
        var audio = LocalOffer.Parse(Offer).Find("2")!;

        var codec = Assert.Single(audio.Codecs);
        Assert.Equal("audio/opus", codec.MimeType);
        Assert.Equal(2, codec.Channels);
        Assert.Equal(3333u, audio.Ssrc);
        Assert.Equal(0u, audio.RtxSsrc);
    }

    [Fact]
    public void OutboundOfferKeepsOnlyCodecsTheSfuCarriesWithinLimits()
    {
        var many = string.Concat(Enumerable.Range(0, 40).Select(index =>
            $"a=rtpmap:{index + 30} {(index % 2 == 0 ? "H265" : "VP8")}/90000\r\n"));
        var extensions = string.Concat(Enumerable.Range(1, 20).Select(id => $"a=extmap:{id} urn:test:{id}\r\n"));
        var sdp = $"v=0\r\nm=video 9 UDP/TLS/RTP/SAVPF 0\r\na=mid:5\r\na=sendonly\r\n{many}{extensions}a=ssrc:9 cname:x\r\n";

        var offer = LocalOffer.Parse(sdp).Sections.Single().ToOutboundOffer();

        Assert.Equal("5", offer.Mid);
        Assert.Equal(9u, offer.SSRC);
        Assert.Equal(20, offer.Codecs.Count);
        Assert.All(offer.Codecs, codec => Assert.Equal("video/VP8", codec.MimeType));
        Assert.Equal(16, offer.HeaderExtensions.Count);
        Assert.Empty(offer.Rids);
    }
}
