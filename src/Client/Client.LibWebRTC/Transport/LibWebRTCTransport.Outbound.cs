using System.Globalization;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Client.WebRTC.Sdp;
using Microsoft.Extensions.Logging;
using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Client.LibWebRTC.Transport;

public sealed partial class LibWebRTCTransport
{
    /// <summary>
    /// A track on its way to its section: captured, waiting for the offer and the producer. The capture is
    /// started once the SFU took it.
    /// </summary>
    private sealed class PendingSend
    {
        public required OutboundStart Start { get; init; }
        public required string Kind { get; init; }
        public OutgoingVideo? Video { get; init; }
        public OutgoingSound? Sound { get; init; }
        public bool IsMicrophone { get; init; }

        /// <summary>The section it is sent in: an emptied one of ours, or a new one the offer adds.</summary>
        public Slot? Slot { get; set; }
        public OfferedSection? Offered { get; set; }
        public OutboundTrack? Outbound { get; set; }
    }

    public async Task<IReadOnlyList<OutboundTrack?>> StartOutboundsAsync(IReadOnlyList<OutboundStart> starts,
        PublishOutbounds publish)
    {
        var results = new OutboundTrack?[starts.Count];
        var pending = new PendingSend?[starts.Count];

        // Never inside the lock: the peer waits for the threads of libwebrtc, and its callbacks on them wait
        // for the lock; a capture waits for its own threads
        for (var index = 0; index < starts.Count; index++)
            pending[index] = await Task.Run(() => Prepare(starts[index])).ConfigureAwait(false);

        if (pending.All(send => send == null))
            return results;

        if (!await TakeOfferTurnAsync().ConfigureAwait(false))
        {
            Discard(pending);
            return results;
        }

        IMediaPeer? peer;
        OfferRound round;
        List<Slot> offeredSlots;

        lock (_lock)
        {
            peer = _peer;

            if (_isDisposed || peer == null)
                peer = null;

            foreach (var send in pending.OfType<PendingSend>())
                send.Slot = ClaimSendingSlot(send);

            offeredSlots = _slots.ToList();
            round = new OfferRound();
            _offerRound = round;
        }

        if (peer == null)
        {
            Discard(pending);
            CompleteNegotiation();
            return results;
        }

        string? localOffer;

        try
        {
            List<SendSection> sends;

            lock (_lock)
            {
                var starting = pending.OfType<PendingSend>().ToList();

                // The sections that go on, without the ones the starts take over; then those, in theirs; the new
                // sections come last, in the order of the starts
                sends = BuildSends().Where(send => starting.All(item => item.Slot?.Mid != send.Mid)).ToList();
                sends.AddRange(starting.Where(send => send.Slot != null)
                    .Select(send => new SendSection(send.Slot!.Mid, send.Kind, send.Video?.Source, send.Sound?.Source)));
                sends.AddRange(starting.Where(send => send.Slot == null)
                    .Select(send => new SendSection(null, send.Kind, send.Video?.Source, send.Sound?.Source)));
            }

            // Outside the lock, as every call of the peer: it waits for the signaling thread, which may be
            // waiting for the lock itself to hand over the statistics
            peer.Offer(sends);

            localOffer = await round.Offered.Task.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogNegotiationFailed(_sessionId, exception.Message);
            localOffer = null;
        }

        if (localOffer == null)
        {
            lock (_lock)
            {
                foreach (var slot in pending.Select(send => send?.Slot).OfType<Slot>().Where(IsClaimed))
                {
                    slot.OutboundId = null;
                    slot.IsPaused = false;
                }
            }

            Discard(pending);
            CompleteNegotiation();
            // Puts the sections we claimed back to what they sent before
            Negotiate();
            return results;
        }

        var offer = LocalOffer.Parse(localOffer);
        var added = pending.OfType<PendingSend>().Where(send => send.Slot == null).ToList();
        // The peer puts the sections it adds last. Not counted from our slots: a slot of a voice the SFU announced
        // meanwhile is ours already, but not the peer's until the round of the SFU that waits for this one
        var addedSections = offer.Sections.Skip(Math.Max(0, offer.Sections.Count - added.Count)).ToList();

        lock (_lock)
        {
            if (addedSections.Count != added.Count)
                LogOfferSectionsMismatch(_sessionId, addedSections.Count, added.Count);

            for (var index = 0; index < added.Count && index < addedSections.Count; index++)
            {
                var mid = addedSections[index].Mid;
                var taken = _slots.Where(item => item.Mid == mid).ToList();

                var slot = new Slot { Mid = mid, IsSend = true, Kind = added[index].Kind };
                _slots.Add(slot);
                offeredSlots.Add(slot);
                added[index].Slot = slot;

                // A slot the peer did not know had the mid the peer gave to its new section: the slot moves to
                // another one, which the round of the SFU that waits brings to the peer
                foreach (var moved in taken)
                {
                    moved.Mid = NextMid();
                    LogSlotMidMoved(_sessionId, mid, moved.Mid);
                }
            }

            // The sections of the peer in its order, then the slots it has yet to hear of: the m-lines of the next
            // round of the SFU must keep the order the peer has
            var known = offer.Sections
                .Select(section => _slots.FirstOrDefault(item => item.Mid == section.Mid))
                .OfType<Slot>()
                .ToList();
            var unknown = _slots.Except(known).ToList();
            _slots.Clear();
            _slots.AddRange(known);
            _slots.AddRange(unknown);

            foreach (var send in pending.OfType<PendingSend>())
                send.Offered = send.Slot != null ? offer.Find(send.Slot.Mid) : null;
        }

        // libwebrtc offers every common H.264 profile, so the offer says the one the encoder makes
        var offers = pending.Select(send => send?.Offered?.ToOutboundOffer() is { } item
            ? item with { H264Profile = send.Video?.Capture.Profile ?? H264Profile.ConstrainedBaseline }
            : null).ToList();
        IReadOnlyList<OutboundTrack?>? published = null;

        try
        {
            if (offers.Any(item => item != null))
                published = await publish(offers).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogPublishFailed(exception, _sessionId);
        }

        string answer;

        lock (_lock)
        {
            for (var index = 0; index < pending.Length; index++)
            {
                if (pending[index] is not { } send)
                    continue;

                var outbound = published != null && index < published.Count ? published[index] : null;

                // A picture is encoded before the SFU answers: one it takes in another codec, as the settings of
                // the session changed meanwhile, could not be sent
                // so is one in another H.264 profile than the encoder makes
                var isCodecChanged = outbound != null && send.Start is VideoOutboundStart video &&
                                     (RtpCodec.VideoCodecOf(outbound.MimeType) != video.Codec ||
                                      (video.Codec == VideoCodec.H264 && send.Video is { } sent &&
                                       outbound.Profile != sent.Capture.Profile));

                if (send.Slot is not { } slot || send.Offered is not { } offered || outbound == null || isCodecChanged ||
                    _isDisposed || _peer != peer || !_outbounds.TryAdd(outbound.Id, outbound))
                {
                    if (send.Slot is { } refused)
                    {
                        refused.IsPaused = false;
                        refused.OutboundId = null;
                        refused.LastCodec ??= FirstCodecOf(send.Offered);
                        LogOutboundRefused(_sessionId, send.Start.MediaType, send.Start.SourceType, refused.Mid);
                    }

                    continue;
                }

                send.Outbound = outbound;
                slot.OutboundId = outbound.Id;
                slot.IsPaused = false;
                slot.LastCodec = send.Video != null
                    ? SendSections.VideoCodecOf(outbound, send.Video, offered.FormatParametersOf(outbound.PayloadType))
                    : SendSections.SoundCodecOf(outbound);
                slot.HeaderExtensions = SendSections.HeaderExtensionsOf(outbound, offered);
                slot.LastCodec = SendSections.WithFeedback(slot.LastCodec, slot.HeaderExtensions);

                if (send.Video != null)
                    _outgoingVideos[outbound.Id] = send.Video;
                if (send.Sound != null)
                    _outgoingSounds[outbound.Id] = send.Sound;
                if (send.IsMicrophone)
                    _isMicrophoneMuted = false;

                results[index] = outbound;
            }

            answer = BuildAnswer(offer, offeredSlots.Where(slot => offer.Find(slot.Mid) != null).ToList());
        }

        LogRemoteDescription(_sessionId, answer);

        try
        {
            peer.Answer(answer);
        }
        catch (Exception exception)
        {
            LogNegotiationFailed(_sessionId, exception.Message);
            CompleteNegotiation();
        }

        // What the SFU did not take goes; what it took starts now, the pictures before the answer would go
        // nowhere, and libwebrtc asks for a keyframe with its first one anyway
        for (var index = 0; index < pending.Length; index++)
        {
            if (pending[index] is not { } send)
                continue;

            if (results[index] is not { } outbound)
            {
                Discard(send);
                continue;
            }

            if (!StartCapture(send, outbound))
            {
                StopOutbound(outbound.Id);
                results[index] = null;
            }
        }

        return results;
    }

    /// <summary>A codec of the offer of a section, for answering it inactive.</summary>
    private static RtpCodec? FirstCodecOf(OfferedSection? offered) => offered?.Codecs.FirstOrDefault() is { } first
        ? new RtpCodec
        {
            PayloadType = first.PayloadType,
            EncodingName = RtpCodec.EncodingNameOf(first.MimeType),
            ClockRate = first.ClockRate,
            Channels = first.Channels > 0 ? first.Channels : null,
            FormatParameters = string.IsNullOrEmpty(first.FormatParameters) ? null : first.FormatParameters
        }
        : null;

    /// <summary>Makes what a start sends, not yet started; null when it cannot be captured.</summary>
    private PendingSend? Prepare(OutboundStart start)
    {
        IMediaPeer? peer;

        lock (_lock)
            peer = _isDisposed ? null : _peer;

        if (peer == null)
            return null;

        switch (start)
        {
            case AudioOutboundStart { SourceType: MediaSourceType.Microphone } microphone:
                if (!peer.SetMicrophone(microphone.Input, microphone.NoiseSuppression, microphone.IsEchoCancellationEnabled,
                        microphone.IsAutoGainControlEnabled))
                    return null;

                peer.SetMicrophoneVolume(microphone.Volume);
                peer.SetVoiceGate(microphone.VoiceGate);
                return new PendingSend { Start = start, Kind = AudioKind, IsMicrophone = true };

            case AudioOutboundStart { SourceType: MediaSourceType.Screen } sound:
            {
                // A sound the peer captures itself is its own source as well, as the one a browser shares
                if (peer.CreateAudioCapture(sound.Input) is { } own)
                    return new PendingSend
                    {
                        Start = start, Kind = AudioKind, Sound = new OutgoingSound(own, own) { Volume = sound.Volume }
                    };

                // A screen is heard as it plays: nothing of the microphone, its gate or its volume applies
                if (CreateSoundCapture(sound.Input) is not { } capture)
                {
                    LogSoundCaptureFailed(_sessionId, sound.Input);
                    return null;
                }

                if (peer.CreateAudioSource() is not { } source)
                {
                    capture.Dispose();
                    return null;
                }

                return new PendingSend
                {
                    Start = start, Kind = AudioKind, Sound = new OutgoingSound(capture, source) { Volume = sound.Volume }
                };
            }

            case VideoOutboundStart video when CreateVideo(peer, video.SourceType, video.Codec, video.Input, video.Settings) is { } outgoing:
                return new PendingSend { Start = start, Kind = VideoKind, Video = outgoing };

            default:
                return null;
        }
    }

    /// <summary>
    /// The capture and the libwebrtc source of a screen or a camera: <see cref="IVideoMedia"/> captures and
    /// encodes it, or the peer does both itself (<see cref="IMediaPeer.CreateVideoCapture"/>); libwebrtc
    /// sends the pictures. What is sent also comes back through <see cref="VideoFrameReady"/>, as our own
    /// screen is not received from the SFU.
    /// </summary>
    private OutgoingVideo? CreateVideo(IMediaPeer peer, MediaSourceType sourceType, VideoCodec codec, VideoInput input,
        ScreenShareSettings settings)
    {
        // Pictures the host encodes itself go out as they are, whatever the engine
        var ownCapture = input is EncodedVideoInput ? null : peer.CreateVideoCapture(input, settings, codec);
        var capture = input is EncodedVideoInput encoded
            ? encoded.CreateCapture(codec, settings)
            : ownCapture ?? _video?.CreateCapture(input, settings, codec, _sessionId.ToString(CultureInfo.InvariantCulture));

        if (capture == null)
        {
            LogCaptureFailed(_sessionId, input, codec, _video == null
                ? "No media engine captures it: register one with AddGStreamerMedia(), or send an EncodedVideoInput"
                : "Failed to create the capture; see the media backend logs");
            return null;
        }

        var video = new OutgoingVideo(capture, settings, kbps => LogScreenBitrate(_sessionId, kbps));

        // The size is what libwebrtc takes the stream for: the one of the setting, as wide as a usual screen.
        // It only sizes what libwebrtc expects; the viewer takes the real one from the stream itself
        var height = settings.ExpectedHeight;
        var width = (height * 16 / 9 + 1) & ~1;

        if (((IVideoSendSource?)ownCapture ?? peer.CreateVideoSource(width, height, settings.Framerate, video)) is not { } source)
        {
            capture.Dispose();
            LogCaptureFailed(_sessionId, input, codec,
                $"Failed to create the libwebrtc video source ({width}x{height} at {settings.Framerate} fps)");
            return null;
        }

        video.Source = source;
        capture.EncodedFrameReady += source.Push;
        return video;
    }

    /// <summary>Starts what the SFU took. False when the capture failed to start.</summary>
    private bool StartCapture(PendingSend send, OutboundTrack outbound)
    {
        if (send.IsMicrophone)
        {
            IMediaPeer? peer;

            lock (_lock)
                peer = _peer;

            peer?.SetMicrophoneEnabled(true);
            LogOutboundStarted(_sessionId, outbound.SSRC);
            return true;
        }

        if (send.Sound is { } sound)
        {
            sound.Failed += () => ScreenSoundFailed?.Invoke(outbound.Id);

            if (!sound.Start())
                return false;

            LogScreenSoundStarted(_sessionId, outbound.SSRC);
            return true;
        }

        if (send.Video is not { } video)
            return false;

        WireVideo(video, outbound);
        LastCaptureFailure = null;

        if (!video.Capture.Start())
        {
            LastCaptureFailure = video.Capture.StartFailure;
            LogCaptureFailed(_sessionId, ((VideoOutboundStart)send.Start).Input, ((VideoOutboundStart)send.Start).Codec,
                "Failed to start the capture; see the media backend logs");
            return false;
        }

        LogScreenStarted(_sessionId, outbound.SSRC, video.Capture.Description);
        return true;
    }

    private void WireVideo(OutgoingVideo video, OutboundTrack outbound)
    {
        video.Capture.Failed += exception =>
        {
            // The track outlives a replaced capture, whose failure says nothing of the new one
            lock (_lock)
                if (_outgoingVideos.GetValueOrDefault(outbound.Id) != video)
                    return;

            VideoCaptureFailed?.Invoke(outbound.Id, exception.Message);
        };
        video.Capture.PreviewFrameReady += frame => VideoFrameReady?.Invoke(outbound.UserId, outbound.SourceType, frame);

        // A peer that draws what it sends itself shows it as it shows what it receives
        if (video.Capture is IPeerVideoCapture { PreviewSurface: { } surface })
            VideoSurfaceChanged?.Invoke(outbound.UserId, outbound.SourceType, surface);
    }

    /// <summary>Takes away the picture a peer drew of what a track sent, once the track stops.</summary>
    private void DropPreviewSurface(OutgoingVideo? video, OutboundTrack outbound)
    {
        if (video?.Capture is IPeerVideoCapture { PreviewSurface: not null })
            VideoSurfaceChanged?.Invoke(outbound.UserId, outbound.SourceType, null);
    }

    private void Discard(IEnumerable<PendingSend?> sends)
    {
        foreach (var send in sends.OfType<PendingSend>())
            Discard(send);
    }

    /// <summary>Lets go of what a start made, when it does not send.</summary>
    private void Discard(PendingSend send)
    {
        send.Video?.Dispose();
        send.Sound?.Dispose();

        if (!send.IsMicrophone)
            return;

        IMediaPeer? peer;
        bool isLastMicrophone;

        lock (_lock)
        {
            peer = _peer;
            isLastMicrophone = !_outbounds.Values.Any(IsMicrophone);
        }

        if (isLastMicrophone)
            peer?.StopMicrophone();
    }

    public bool ReplaceOutbound(OutboundTrack outbound, VideoInput input, ScreenShareSettings settings)
    {
        if (RtpCodec.VideoCodecOf(outbound.MimeType) is not { } codec)
            return false;

        IMediaPeer? peer;

        lock (_lock)
        {
            peer = _peer;

            if (peer == null || !_outbounds.ContainsKey(outbound.Id))
                return false;
        }

        var replacement = CreateVideo(peer, outbound.SourceType, codec, input, settings);

        // The producer stays in its H.264 profile: pictures of another one need a new share
        if (replacement != null && codec == VideoCodec.H264 && replacement.Capture.Profile != outbound.Profile)
        {
            replacement.Dispose();
            return false;
        }

        OutgoingVideo? previous;

        lock (_lock)
        {
            if (_peer != peer || !_outbounds.ContainsKey(outbound.Id))
            {
                replacement?.Dispose();
                return false;
            }

            _outgoingVideos.Remove(outbound.Id, out previous);

            if (replacement != null)
            {
                _outgoingVideos[outbound.Id] = replacement;

                // The bitrates of the section bound the estimate of libwebrtc: they follow the new settings, or it
                // would stay under the ceiling of the first start
                if (_slots.FirstOrDefault(item => item.IsSend && item.OutboundId == outbound.Id) is { LastCodec: { } last } slot)
                    slot.LastCodec = SendSections.WithFeedback(
                        SendSections.VideoCodecOf(outbound, replacement, SendSections.WithoutBitrates(last.FormatParameters)),
                        slot.HeaderExtensions);
            }
        }

        // Outside the lock: stopping the capture waits for its threads
        previous?.Dispose();

        if (replacement == null)
        {
            Negotiate();
            return false;
        }

        WireVideo(replacement, outbound);

        if (!replacement.Capture.Start())
        {
            LogCaptureFailed(_sessionId, input, codec, "Failed to start the capture; see the media backend logs");
            Negotiate();
            return false;
        }

        LogScreenStarted(_sessionId, outbound.SSRC, replacement.Capture.Description);

        // The round of the SFU puts the new source into the section, which keeps its stream
        return Negotiate();
    }

    /// <summary>
    /// Gives a start a section we send in: an emptied one of its kind, the paused one of a screen for a
    /// screen. Null for a new section the offer adds. Only inside the lock.
    /// </summary>
    private Slot? ClaimSendingSlot(PendingSend send)
    {
        var isScreen = send.Start is VideoOutboundStart { SourceType: MediaSourceType.Screen };

        // A screen goes on in the stream of the paused producer, which the SFU then resumes
        var slot = (isScreen ? _slots.FirstOrDefault(item => item.IsSend && item.IsPaused && item.OutboundId == null) : null)
                   ?? _slots.FirstOrDefault(item => item.IsSend && !item.IsPaused && item.OutboundId == null &&
                                                    item.Kind == send.Kind && !IsClaimed(item));

        if (slot != null)
            slot.OutboundId = ClaimMarker;

        return slot;
    }

    // Marks a section claimed by a start until the SFU answers it; never an id of the SFU
    private const string ClaimMarker = "\0claimed";

    private static bool IsClaimed(Slot slot) => slot.OutboundId == ClaimMarker;

    public void StopOutbound(string outboundId)
    {
        IMediaPeer? peer;
        OutgoingVideo? video;
        OutgoingSound? sound;
        bool isMicrophone;
        bool isLastMicrophone;
        OutboundTrack? outbound;

        lock (_lock)
        {
            if (!_outbounds.Remove(outboundId, out outbound))
                return;

            _outgoingVideos.Remove(outboundId, out video);
            _outgoingSounds.Remove(outboundId, out sound);

            foreach (var slot in _slots.Where(slot => slot.OutboundId == outboundId))
            {
                slot.OutboundId = null;

                // The SFU only pauses a screen that stops, see Slot.IsPaused
                slot.IsPaused = video != null && outbound.SourceType == MediaSourceType.Screen;
            }

            peer = _peer;
            isMicrophone = IsMicrophone(outbound);
            isLastMicrophone = !_outbounds.Values.Any(IsMicrophone);
        }

        // Outside the lock: stopping the capture waits for its threads
        DropPreviewSurface(video, outbound);
        video?.Dispose();
        sound?.Dispose();

        if (isMicrophone && isLastMicrophone)
            peer?.StopMicrophone();

        Negotiate();
    }

    public bool SwitchOutboundInput(string outboundId, VideoInput input)
    {
        OutgoingVideo? video;

        lock (_lock)
            _outgoingVideos.TryGetValue(outboundId, out video);

        return video?.SwitchInput(input) == true;
    }

    public void SetOutboundPreviewShown(string outboundId, bool isShown)
    {
        OutgoingVideo? video;

        lock (_lock)
            _outgoingVideos.TryGetValue(outboundId, out video);

        video?.SetPreviewShown(isShown);
    }

    public void SetOutboundPreviewHeight(string outboundId, int height)
    {
        OutgoingVideo? video;

        lock (_lock)
            _outgoingVideos.TryGetValue(outboundId, out video);

        video?.SetPreviewHeight(height);
    }

    public bool SetOutboundMuted(string outboundId, bool isMuted)
    {
        lock (_lock)
        {
            if (_outgoingSounds.TryGetValue(outboundId, out var sound))
            {
                sound.IsMuted = isMuted;
                return true;
            }
        }

        if (FindOutboundPeer(outboundId) is not { } peer)
            return false;

        lock (_lock)
            _isMicrophoneMuted = isMuted;

        peer.SetMicrophoneEnabled(!isMuted);
        return true;
    }

    public void SetOutboundVolume(string outboundId, double volume)
    {
        lock (_lock)
        {
            if (_outgoingSounds.TryGetValue(outboundId, out var sound))
            {
                sound.Volume = volume;
                return;
            }
        }

        FindOutboundPeer(outboundId)?.SetMicrophoneVolume(volume);
    }

    public void SetOutboundInput(string outboundId, AudioInput input, NoiseSuppressionLevel noiseSuppression,
        bool isEchoCancellationEnabled, bool isAutoGainControlEnabled)
    {
        OutgoingSound? sound;

        lock (_lock)
            sound = _outgoingSounds.GetValueOrDefault(outboundId);

        if (sound == null)
        {
            FindOutboundPeer(outboundId)?.SetMicrophone(input, noiseSuppression, isEchoCancellationEnabled,
                isAutoGainControlEnabled);
            return;
        }

        // A sound the peer captures itself is its own source: the section takes the new one in the next round
        if (FindPeer()?.CreateAudioCapture(input) is { } own)
        {
            var replacement = new OutgoingSound(own, own);
            bool isReplaced;

            lock (_lock)
            {
                isReplaced = _outgoingSounds.TryGetValue(outboundId, out var current) && current == sound;
                if (isReplaced)
                    _outgoingSounds[outboundId] = replacement;
            }

            if (!isReplaced)
            {
                replacement.Dispose();
                return;
            }

            replacement.Failed += () => ScreenSoundFailed?.Invoke(outboundId);
            sound.Dispose();

            if (replacement.Start())
                Negotiate();
            else
                LogSoundCaptureFailed(_sessionId, input);
            return;
        }

        // Outside the lock: stopping the old capture waits for its thread
        if (CreateSoundCapture(input) is { } capture)
            sound.Replace(capture);
        else
            LogSoundCaptureFailed(_sessionId, input);
    }

    private IMediaPeer? FindPeer()
    {
        lock (_lock)
            return _isDisposed ? null : _peer;
    }

    // The sound a host writes itself needs no media engine
    private IAudioCapture? CreateSoundCapture(AudioInput input) => input is PcmAudioInput pcm
        ? new PcmAudioCapture(pcm)
        : _audio?.CreateCapture(input, _sessionId.ToString(CultureInfo.InvariantCulture));

    public void SetVoiceGate(string outboundId, VoiceGateOptions? voiceGate) =>
        FindOutboundPeer(outboundId)?.SetVoiceGate(voiceGate);

    /// <summary>The peer, while it sends the track of the microphone.</summary>
    private IMediaPeer? FindOutboundPeer(string outboundId)
    {
        lock (_lock)
            return _outbounds.TryGetValue(outboundId, out var outbound) && IsMicrophone(outbound) ? _peer : null;
    }

    private static bool IsMicrophone(OutboundTrack outbound) =>
        outbound.MediaType == MediaType.Audio && outbound.SourceType == MediaSourceType.Microphone;
}
