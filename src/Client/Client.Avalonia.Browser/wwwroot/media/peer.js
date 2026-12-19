// The peer connection of a hybrid session in the browser: the same rounds as flowrate_peer.cc of the
// desktop, over RTCPeerConnection. All of SDP is built and read in C# (Client.WebRTC); this only makes and
// applies descriptions, captures the microphone and plays the voices.
//
// The screens and cameras we watch the browser decodes and plays itself, each in a <video>, see video-receive.js.
//
// The microphone goes through WebAudio: capture -> input volume -> the worklet of the voice gate -> the track
// we send, see MicrophoneChain in audio.js. The voices go back through it too: one gain per section, which is
// the volume of the participant, then the output volume and device of audio.js.

import { audioContext, voiceOutput, openMicrophone, MicrophoneChain, gateOptions, noiseSuppressionOf, describeError } from './audio.js';
import { VideoReceiver, placeSurface } from './video-receive.js';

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
    }

    emit(kind, first, second) {
        if (!this.closed)
            this.callback(kind, first ?? '', second ?? '');
    }

    fail(step, error) {
        this.emit(Event.failed, `${step}: ${error?.message ?? error ?? 'unknown'}`);
    }

    // A section we send in sends its track; a section that stopped stays, emptied
    async attach(transceiver, sends) {
        if (transceiver.stopped || transceiver.currentDirection === 'stopped')
            return;

        const mid = transceiver.mid;
        const send = mid !== null ? sends.find(section => section.mid === mid) : undefined;

        if (send !== undefined) {
            transceiver.direction = 'sendonly';
            // No pictures from the browser yet: a video section is kept silent, as a stopped screen is
            await transceiver.sender.replaceTrack(transceiver.receiver.track.kind === 'audio' ? this.microphoneTrack : null);
        } else if (transceiver.sender.track !== null) {
            await transceiver.sender.replaceTrack(null);
            transceiver.direction = 'recvonly';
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
    }

    async offer(sends) {
        const added = [];

        try {
            for (const transceiver of this.connection.getTransceivers())
                await this.attach(transceiver, sends);

            for (const send of sends.filter(section => section.mid === null)) {
                const isAudio = send.kind !== 'video';
                added.push(this.connection.addTransceiver(isAudio ? this.microphoneTrack : 'video', { direction: 'sendonly' }));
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

        this.emit(Event.negotiated, local);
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
