// The peer connection of a hybrid session in the browser: the same rounds as flowrate_peer.cc of the
// desktop, over RTCPeerConnection. All of SDP is built and read in C# (Client.WebRTC); this only makes and
// applies descriptions, captures the microphone and plays the voices.
//
// The screens and cameras we watch the browser decodes and plays itself, each in a <video>, see video-receive.js.
// The screen we show and its sound the browser captures and encodes itself too, see capture.js: a section we send
// a screen in takes the track of the capture, in the codec .NET chose and under its bitrate and rate.
//
// The microphone goes through WebAudio: capture -> input volume -> the worklet of the voice gate -> the track
// we send, see MicrophoneChain in audio.js. The voices go back through it too: one gain per section, which is
// the volume of the participant, then the output volume and device of audio.js.

import { audioContext, voiceOutput, openMicrophone, MicrophoneChain, gateOptions, noiseSuppressionOf, describeError } from './audio.js';
import { VideoReceiver, placeSurface } from './video-receive.js';
import { videoTrack, audioTrack, addTrackListener } from './capture.js';

/**
 * The codecs a new video section offers, the chosen one first and only it, with the resending and the protection
 * the browser has: the SFU takes what we offer, so nothing else can be picked. Null where the browser does not
 * send it, and the section offers all of its own.
 */
function codecPreferences(mimeType) {
    const codecs = RTCRtpSender.getCapabilities?.('video')?.codecs ?? [];
    const wanted = mimeType.toLowerCase();
    let chosen = codecs.filter(codec => codec.mimeType.toLowerCase() === wanted);

    // H.264 as the encoders of the desktop send it: Constrained Baseline in packetization mode 1
    if (wanted === 'video/h264') {
        const baseline = chosen.filter(codec => /profile-level-id=42e0/i.test(codec.sdpFmtpLine ?? '') &&
            /packetization-mode=1/.test(codec.sdpFmtpLine ?? ''));
        if (baseline.length > 0)
            chosen = baseline;
    }

    if (chosen.length === 0)
        return null;

    const helpers = codecs.filter(codec => ['video/rtx', 'video/red', 'video/ulpfec'].includes(codec.mimeType.toLowerCase()));
    return [...chosen, ...helpers];
}

// What BrowserMediaPeer passes as the kind of a callback
const Event = {
    state: 0,
    negotiated: 1,
    offered: 2,
    failed: 3,
    stats: 4,
    microphoneFailed: 5,
    microphoneLost: 6,
    videoSize: 7,
    videoDecoding: 8,
    videoStats: 9,
};

// RTCPeerConnectionState in the order of WebRTCConnectionState
const States = ['new', 'connecting', 'connected', 'disconnected', 'failed', 'closed'];

// How often the levels of the voices are read: an analyser of 2048 samples covers ~43 ms at 48 kHz, so
// nearly every sample is seen and the peak of a stats period is a real one
const LevelInterval = 40;
const AnalyserSize = 2048;

/** The highest absolute sample an analyser holds now, 0..1. */
function peakOf(analyser, buffer) {
    analyser.getFloatTimeDomainData(buffer);
    let peak = 0;
    for (let i = 0; i < buffer.length; i++) {
        const sample = Math.abs(buffer[i]);
        if (sample > peak)
            peak = sample;
    }
    return Math.min(1, peak);
}

class Peer {
    constructor(callback) {
        this.callback = callback;
        this.closed = false;
        this.ctx = audioContext();

        this.connection = new RTCPeerConnection({ bundlePolicy: 'max-bundle', rtcpMuxPolicy: 'require' });
        this.connection.addEventListener('connectionstatechange', () => {
            const state = States.indexOf(this.connection.connectionState);
            if (state >= 0)
                this.emit(Event.state, String(state));
        });
        this.video = new VideoReceiver(this.connection, {
            size: (inbound, width, height) => this.emit(Event.videoSize, inbound, `${width}x${height}`),
            decoding: (mid, inbound, json) => this.emit(Event.videoDecoding, mid, json),
            stats: json => this.emit(Event.videoStats, json),
        });
        this.connection.addEventListener('track', event => this.attachVoice(event.transceiver));

        // The microphone track exists from the start, silent until a capture is connected to it, as the
        // one of the desktop is until samples are pushed into it
        // The level is measured after the input volume and before the gate and the track that mutes it
        this.microphone = new MicrophoneChain(peak => {
            if (this.microphone.hasCapture)
                this.microphonePeak = Math.max(this.microphonePeak, peak);
        }, () => { });
        this.destination = this.ctx.createMediaStreamDestination();
        this.microphone.output.connect(this.destination);
        this.microphoneTrack = this.destination.stream.getAudioTracks()[0];
        this.microphoneTrack.enabled = false;
        this.captureRequest = 0;
        this.capture = null;
        this.microphonePeak = 0;

        // The voices by mid, and the volumes set before their tracks came
        this.voices = new Map();
        this.volumes = new Map();

        this.buffer = new Float32Array(AnalyserSize);
        this.levelTimer = setInterval(() => this.readLevels(), LevelInterval);

        // The round we offer, between its offer and the answer of the SFU
        this.offered = null;

        // What each section we send a capture in may send, by mid: { maxBitrate, maxFramerate }
        this.limits = new Map();

        // The capture each section we send in carries, by mid: a camera gets its track after the round that added it
        this.captureOf = new Map();
        this.stopListening = addTrackListener(id => this.onTrack(id));
    }

    async onTrack(id) {
        for (const transceiver of this.connection.getTransceivers()) {
            const mid = transceiver.mid;
            if (mid === null || this.captureOf.get(mid) !== id || transceiver.receiver.track.kind !== 'video')
                continue;
            try {
                await transceiver.sender.replaceTrack(videoTrack(id));
            } catch (error) {
                console.warn(`[peer] track of mid ${mid} not set: ${error?.message ?? error}`);
            }
        }
        this.applyLimits();
    }

    emit(kind, first, second) {
        if (!this.closed)
            this.callback(kind, first ?? '', second ?? '');
    }

    fail(step, error) {
        this.emit(Event.failed, `${step}: ${error?.message ?? error ?? 'unknown'}`);
    }

    /**
     * The track of a section we send in: the microphone, or the capture the send names; null keeps a video section
     * silent, as a paused screen is.
     */
    trackOf(send, kind) {
        if (kind === 'audio')
            return send.capture ? audioTrack(send.capture) : this.microphoneTrack;
        return send.capture ? videoTrack(send.capture) : null;
    }

    /**
     * Offers only the chosen codec in a section we send a capture in. A section taken over from a paused screen
     * would otherwise offer again just what its last round agreed on, and the SFU would find no other codec in it.
     * Only for our own offers: in a round of the SFU the codec is already the one it offers.
     */
    preferCodec(transceiver, send) {
        if (transceiver.receiver.track.kind !== 'video' || !send.codec || typeof transceiver.setCodecPreferences !== 'function')
            return;
        const preferences = codecPreferences(send.codec);
        if (preferences !== null)
            transceiver.setCodecPreferences(preferences);
    }

    // A section we send in sends its track; a section that stopped stays, emptied
    async attach(transceiver, sends, isOffering = false) {
        if (transceiver.stopped || transceiver.currentDirection === 'stopped')
            return;

        const mid = transceiver.mid;
        const send = mid !== null ? sends.find(section => section.mid === mid) : undefined;

        if (send !== undefined) {
            transceiver.direction = 'sendonly';
            this.remember(mid, send);
            if (isOffering)
                this.preferCodec(transceiver, send);
            const track = this.trackOf(send, transceiver.receiver.track.kind);
            if (transceiver.sender.track !== track)
                await transceiver.sender.replaceTrack(track);
        } else if (transceiver.sender.track !== null) {
            this.limits.delete(mid);
            this.captureOf.delete(mid);
            await transceiver.sender.replaceTrack(null);
            transceiver.direction = 'recvonly';
        }
    }

    remember(mid, send) {
        if (send.capture)
            this.captureOf.set(mid, send.capture);
        else
            this.captureOf.delete(mid);

        if (send.maxBitrate > 0)
            this.limits.set(mid, { maxBitrate: send.maxBitrate, maxFramerate: send.maxFramerate });
        else
            this.limits.delete(mid);
    }

    // The bitrate and the rate of each capture we send, once the round gave its sender the encodings
    async applyLimits() {
        for (const transceiver of this.connection.getTransceivers()) {
            const limit = transceiver.mid !== null ? this.limits.get(transceiver.mid) : undefined;
            if (limit === undefined || transceiver.sender.track === null)
                continue;

            try {
                const parameters = transceiver.sender.getParameters();
                const encoding = parameters.encodings?.[0];
                if (encoding === undefined || (encoding.maxBitrate === limit.maxBitrate && encoding.maxFramerate === limit.maxFramerate))
                    continue;
                encoding.maxBitrate = limit.maxBitrate;
                encoding.maxFramerate = limit.maxFramerate;
                await transceiver.sender.setParameters(parameters);
            } catch (error) {
                // The browser keeps its own limits: the share goes on
                console.warn(`[peer] limits of mid ${transceiver.mid} not set: ${error?.message ?? error}`);
            }
        }
    }

    async negotiate(offer, sends) {
        try {
            await this.connection.setRemoteDescription({ type: 'offer', sdp: offer });
        } catch (error) {
            this.fail('set-remote-description', error);
            return;
        }

        let answer;
        try {
            for (const transceiver of this.connection.getTransceivers())
                await this.attach(transceiver, sends);
            answer = await this.connection.createAnswer();
        } catch (error) {
            this.fail('create-answer', error);
            return;
        }

        try {
            await this.connection.setLocalDescription(answer);
        } catch (error) {
            this.fail('set-local-description', error);
            return;
        }

        this.emit(Event.negotiated, this.connection.localDescription.sdp);
        this.applyLimits();
    }

    async offer(sends) {
        const added = [];

        try {
            for (const transceiver of this.connection.getTransceivers())
                await this.attach(transceiver, sends, true);

            for (const send of sends.filter(section => section.mid === null)) {
                const kind = send.kind !== 'video' ? 'audio' : 'video';
                const transceiver = this.connection.addTransceiver(this.trackOf(send, kind) ?? kind, { direction: 'sendonly' });
                added.push(transceiver);
                transceiver.flowrateSend = send;
                this.preferCodec(transceiver, send);
            }
        } catch (error) {
            this.drop(added);
            this.fail('create-offer', error);
            return;
        }

        let offer;
        try {
            offer = await this.connection.createOffer();
        } catch (error) {
            this.drop(added);
            this.fail('create-offer', error);
            return;
        }

        try {
            await this.connection.setLocalDescription(offer);
        } catch (error) {
            this.drop(added);
            this.fail('set-local-description', error);
            return;
        }

        this.offered = this.connection.localDescription.sdp;
        this.emit(Event.offered, this.offered);
    }

    drop(added) {
        for (const transceiver of added) {
            try {
                transceiver.stop();
            } catch {
                // Already stopped with the connection
            }
        }
    }

    async answer(answer) {
        const local = this.offered;
        this.offered = null;

        if (local === null) {
            this.fail('set-remote-description', 'no offer waits for an answer');
            return;
        }

        try {
            await this.connection.setRemoteDescription({ type: 'answer', sdp: answer });
        } catch (error) {
            this.fail('set-remote-description', error);
            return;
        }

        // The new sections have their mids only now
        for (const transceiver of this.connection.getTransceivers()) {
            if (transceiver.flowrateSend !== undefined && transceiver.mid !== null) {
                this.remember(transceiver.mid, transceiver.flowrateSend);
                delete transceiver.flowrateSend;
            }
        }

        this.emit(Event.negotiated, local);
        this.applyLimits();
    }

    attachVoice(transceiver) {
        const mid = transceiver.mid;
        const track = transceiver.receiver.track;

        if (mid === null || track.kind !== 'audio' || this.voices.has(mid))
            return;

        const stream = new MediaStream([track]);

        // Chrome passes a remote track into WebAudio only while a media element plays it too
        const element = new Audio();
        element.muted = true;
        element.srcObject = stream;
        element.play().catch(() => { });

        const source = this.ctx.createMediaStreamSource(stream);
        const analyser = this.ctx.createAnalyser();
        analyser.fftSize = AnalyserSize;
        const gain = this.ctx.createGain();
        gain.gain.value = this.volumes.get(mid) ?? 1;
        source.connect(analyser);
        source.connect(gain);
        gain.connect(voiceOutput());

        this.voices.set(mid, { element, source, analyser, gain, peak: 0 });
    }

    // The least time the packets of a section are held, in ms; 0 leaves it to the browser, as does one
    // without the property
    setJitterBuffer(mid, minDelayMs) {
        const receiver = this.connection.getTransceivers().find(transceiver => transceiver.mid === mid)?.receiver;
        if (receiver !== undefined && 'jitterBufferTarget' in receiver)
            receiver.jitterBufferTarget = minDelayMs > 0 ? minDelayMs : null;
    }

    setVolume(mid, volume) {
        this.volumes.set(mid, volume);
        const voice = this.voices.get(mid);
        if (voice !== undefined)
            voice.gain.gain.setTargetAtTime(volume, this.ctx.currentTime, 0.01);
    }

    // The levels of the voices before their volumes, as the desktop reads them: a voice turned down still
    // reads as speaking. The one of the microphone comes from its worklet
    readLevels() {
        for (const voice of this.voices.values())
            voice.peak = Math.max(voice.peak, peakOf(voice.analyser, this.buffer));
    }

    setVoiceGate(options) {
        this.microphone.setGate(options);
    }

    setMicrophoneEnabled(isEnabled) {
        this.microphoneTrack.enabled = isEnabled;
    }

    setMicrophoneVolume(volume) {
        this.microphone.setVolume(volume);
    }

    async setMicrophone(deviceId, noiseSuppression, echoCancellation, autoGainControl) {
        const request = ++this.captureRequest;
        this.capture = { deviceId, noiseSuppression, echoCancellation, autoGainControl };

        // A level of NoiseSuppressionLevel: the suppressor of the browser on the capture, RNNoise in the worklet
        const suppression = noiseSuppressionOf(noiseSuppression);
        this.microphone.setDenoise(suppression.neural);

        let stream;
        try {
            stream = await openMicrophone(deviceId, suppression.browser, echoCancellation, autoGainControl);
        } catch (error) {
            if (request === this.captureRequest)
                this.emit(Event.microphoneFailed, describeError(error));
            return;
        }

        // A newer request, a stop or the end of the peer came in the meantime
        if (this.closed || request !== this.captureRequest) {
            stream.getTracks().forEach(track => track.stop());
            return;
        }

        this.microphonePeak = 0;
        this.microphone.attach(stream, () => this.recapture(request));
    }

    // The device went away during the session: the default one takes over, as a system without the chosen
    // device would give it
    recapture(request) {
        if (this.closed || request !== this.captureRequest || this.capture === null)
            return;

        const capture = this.capture;
        this.emit(Event.microphoneLost);
        this.setMicrophone(null, capture.noiseSuppression, capture.echoCancellation, capture.autoGainControl);
    }

    stopMicrophone() {
        this.captureRequest++;
        this.capture = null;
        this.microphoneTrack.enabled = false;
        this.microphone.setGate(null);
        this.microphone.detach();
        this.microphonePeak = 0;
    }

    async requestStats() {
        let report;
        try {
            report = await this.connection.getStats();
        } catch {
            // The next reading comes with the next period
            return;
        }

        const stats = [];
        report.forEach(entry => stats.push(entry));

        // The levels of the voices as entries of their own, as flowrate_webrtc adds them: peaks of 16 bits
        for (const [mid, voice] of this.voices) {
            stats.push({ type: 'flowrate-voice-level', id: `flowrate-voice-level-${mid}`, mid, peak: voice.peak * 32767 });
            voice.peak = 0;
        }

        const microphone = this.microphonePeak;
        this.microphonePeak = 0;
        this.emit(Event.stats, JSON.stringify(stats), String(microphone));
    }

    close() {
        if (this.closed)
            return;

        this.closed = true;
        this.stopListening();
        clearInterval(this.levelTimer);
        this.video.dispose();
        this.microphone.close();

        for (const voice of this.voices.values()) {
            voice.source.disconnect();
            voice.gain.disconnect();
            voice.element.srcObject = null;
        }
        this.voices.clear();
        this.destination.disconnect();
        this.microphoneTrack.stop();
        this.connection.close();
    }
}

// What BrowserMediaPeer imports. Errors of the rounds come back through the callback, never as exceptions

export function create(callback) {
    return new Peer(callback);
}

export function negotiate(peer, offer, sendsJson) {
    peer.negotiate(offer, JSON.parse(sendsJson));
}

export function offer(peer, sendsJson) {
    peer.offer(JSON.parse(sendsJson));
}

export function answer(peer, sdp) {
    peer.answer(sdp);
}

export function setMicrophone(peer, deviceId, noiseSuppression, echoCancellation, autoGainControl) {
    peer.setMicrophone(deviceId, noiseSuppression, echoCancellation, autoGainControl);
}

export function setMicrophoneEnabled(peer, isEnabled) {
    peer.setMicrophoneEnabled(isEnabled);
}

export function setMicrophoneVolume(peer, volume) {
    peer.setMicrophoneVolume(volume);
}

export function stopMicrophone(peer) {
    peer.stopMicrophone();
}

// NaN turns the gate off
export function setVoiceGate(peer, thresholdDb, isVoiceDetectionEnabled, isAdaptiveThresholdEnabled) {
    peer.setVoiceGate(gateOptions(thresholdDb, isVoiceDetectionEnabled, isAdaptiveThresholdEnabled));
}

export function setVolume(peer, mid, volume) {
    peer.setVolume(mid, volume);
}

export function setJitterBuffer(peer, mid, minDelayMs) {
    peer.setJitterBuffer(mid, minDelayMs);
}

// What a video section carries now, as JSON, or null; a new track returns the <video> it plays in
export function receiveVideo(peer, mid, receiveJson) {
    return peer.closed ? null : peer.video.receive(mid, receiveJson === null ? null : JSON.parse(receiveJson));
}

export function placeVideo(element, isShown, x, y, width, height) {
    placeSurface(element, isShown, x, y, width, height);
}

export function requestStats(peer) {
    peer.requestStats();
}

export function close(peer) {
    peer.close();
}
