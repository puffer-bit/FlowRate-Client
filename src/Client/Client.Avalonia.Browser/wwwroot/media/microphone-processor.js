// The microphone after its input volume, on the audio thread: measures it, decides the voice gate and lets
// the sound through it, as VoiceGate of Client.GStreamer does on the desktop. Here the timing of the gate
// does not depend on the one thread of the page, which .NET and the interface keep busy.
//
// RNNoise (rnnoise.wasm, see Build/rnnoise) runs first when it is asked for, as audiornnoise does on the desktop:
// it takes the noise out, tells the gate how likely each 10 ms are a voice, or both. It works in frames of 480
// samples at 48 kHz, so the sound it passes is one frame, 10 ms, late.
//
// Messages in:  { type: 'gate', options: GateOptions | null }
//               { type: 'rnnoise', module: WebAssembly.Module }   the compiled model, once
//               { type: 'denoise', enabled }  whether the sound itself goes out without its noise
//               { type: 'close' }        the chain is gone, the processor ends
// Messages out: { type: 'level', peak }  the loudest sample since the previous one, 0..1, every LevelReport
//               { type: 'gate', open }   the gate opened or closed; never sent while it is off

import { VoiceGateDecision } from './voice-gate.js';

// The level of the gate is read every 10 ms, as the level element of the desktop reports
const LevelIntervalMs = 10;

// Between the level and the valve: the gate learns of a loud interval only once it has measured all of it
const PreRollMs = 20;

// The meter and the stats get one level per this many intervals
const LevelReport = 4;

// What RNNoise takes: 10 ms at 48 kHz, in the scale of 16-bit samples
const FrameSize = 480;
const RnnoiseSampleRate = 48000;
const SampleScale = 32768;

// Below this voice probability a frame is no voice, as VoiceGate.VoiceActivityThreshold of the desktop
const VoiceActivityThreshold = 0.9;

// The detector answers a frame late, and the gate waits for it, as VoiceGate.VoiceDetectionDelay
const VoiceDetectionDelayMs = 30;

/** One RNNoise of the module: its state and a frame in its memory. */
class Rnnoise {
    constructor(module) {
        const { exports } = new WebAssembly.Instance(module, {});
        exports._initialize();
        this.exports = exports;
        this.state = exports.rnnoise_create(0);
        this.frame = exports.malloc(FrameSize * 4);
        if (this.state === 0 || this.frame === 0)
            throw new Error('RNNoise could not allocate its state');
    }

    /** Takes the noise out of `samples` (FrameSize of them, -1..1) in place; returns the voice probability. */
    process(samples) {
        const memory = new Float32Array(this.exports.memory.buffer, this.frame, FrameSize);
        for (let i = 0; i < FrameSize; i++)
            memory[i] = samples[i] * SampleScale;
        const voice = this.exports.rnnoise_process_frame(this.state, this.frame, this.frame);
        for (let i = 0; i < FrameSize; i++)
            samples[i] = memory[i] / SampleScale;
        return voice;
    }

    destroy() {
        this.exports.rnnoise_destroy(this.state);
        this.exports.free(this.frame);
    }
}

// The valve ramps, as VoiceGateFade does: open fast, close slowly enough to keep the tail of a word
const AttackMs = 8;
const ReleaseMs = 200;

class MicrophoneProcessor extends AudioWorkletProcessor {
    constructor() {
        super();

        this.interval = Math.max(1, Math.round(sampleRate * LevelIntervalMs / 1000));
        this.preRoll = Math.round(sampleRate * PreRollMs / 1000);
        this.attackStep = 1 / (sampleRate * AttackMs / 1000);
        this.releaseStep = 1 / (sampleRate * ReleaseMs / 1000);

        this.voiceDelay = Math.round(sampleRate * VoiceDetectionDelayMs / 1000);

        // The ring of the pre-roll: one block more than the longest delay, so a read never meets the write
        this.ring = new Float32Array(this.preRoll + this.voiceDelay + 256);
        this.write = 0;

        this.options = null;
        this.decision = null;
        this.gain = 1;
        this.target = 1;

        this.intervalPeak = 0;
        this.intervalFill = 0;
        this.reportPeak = 0;
        this.reportCount = 0;

        // RNNoise: the module, the instance while it is needed, the frame being filled and the one going out
        this.module = null;
        this.rnnoise = null;
        this.isDenoising = false;
        this.frameIn = new Float32Array(FrameSize);
        this.frameOut = new Float32Array(FrameSize);
        this.frameDry = new Float32Array(FrameSize);
        this.frameFill = 0;

        this.closed = false;
        this.port.onmessage = event => this.receive(event.data);
    }

    receive(message) {
        if (message?.type === 'close') {
            this.closed = true;
            this.setRnnoise(false);
            return;
        }

        if (message?.type === 'rnnoise') {
            // Only at 48 kHz, the rate of its model; audio.js asks the context for it
            this.module = sampleRate === RnnoiseSampleRate ? message.module : null;
            this.updateRnnoise();
            return;
        }

        if (message?.type === 'denoise') {
            this.isDenoising = !!message.enabled;
            this.updateRnnoise();
            return;
        }

        if (message?.type !== 'gate')
            return;

        const options = message.options ?? null;
        if (sameOptions(options, this.options))
            return;

        this.options = options;
        this.updateRnnoise();

        if (options === null) {
            this.target = 1;
            return;
        }

        const now = this.now(0);
        // The valve is open while the gate is off: an open gate first waits out its hold
        const isOpen = this.target === 1;
        this.decision ??= new VoiceGateDecision(options, this.rnnoise !== null);
        this.decision.hasVoiceDetector = this.rnnoise !== null;
        this.decision.setOptions(options, now, isOpen);
    }

    // RNNoise runs while the sound is denoised or the gate is on, as on the desktop: it tells a voice from a key
    // far better once it has heard the room for a while, so voice detection turned on works at once
    updateRnnoise() {
        this.setRnnoise(this.module !== null && (this.isDenoising || this.options !== null));
        if (this.decision !== null)
            this.decision.hasVoiceDetector = this.rnnoise !== null;
    }

    setRnnoise(isNeeded) {
        if (isNeeded && this.rnnoise === null) {
            try {
                this.rnnoise = new Rnnoise(this.module);
            } catch (error) {
                this.module = null;
                this.port.postMessage({ type: 'rnnoiseFailed', error: String(error) });
                return;
            }
            this.frameFill = 0;
            this.frameOut.fill(0);
        } else if (!isNeeded && this.rnnoise !== null) {
            this.rnnoise.destroy();
            this.rnnoise = null;
        }
    }

    // A sample through RNNoise: one frame late, denoised or as it came; each full frame is read by the detector
    denoise(sample, frame) {
        const index = this.frameFill;
        const out = this.isDenoising ? this.frameOut[index] : this.frameDry[index];
        // Read before it is written: what came in a frame ago goes out now
        this.frameIn[index] = sample;
        this.frameDry[index] = sample;

        if (++this.frameFill === FrameSize) {
            this.frameFill = 0;
            this.frameOut.set(this.frameIn);
            const voice = this.rnnoise.process(this.frameOut);
            this.onVoice(voice, frame);
        }
        return out;
    }

    onVoice(probability, frame) {
        if (this.options === null || this.decision === null || !this.decision.isVoiceDetectionActive)
            return;

        // The detector lets a frame through when it is a voice, as on the desktop: its peak, else nothing
        let peak = 0;
        if (probability >= VoiceActivityThreshold)
            for (let i = 0; i < FrameSize; i++)
                peak = Math.max(peak, Math.abs(this.frameOut[i]));
        const peakDb = peak > 0 ? 20 * Math.log10(peak) : -Infinity;

        if (this.decision.onVoice(peakDb, this.now(frame))) {
            this.target = this.decision.isOpen ? 1 : 0;
            this.port.postMessage({ type: 'gate', open: this.decision.isOpen });
        }
    }

    now(frame) {
        return (currentFrame + frame) / sampleRate * 1000;
    }

    process(inputs, outputs) {
        const input = inputs[0]?.[0];
        const output = outputs[0][0];
        const isDetecting = this.decision?.isVoiceDetectionActive === true;
        const delay = this.options === null ? 0 : this.preRoll + (isDetecting ? this.voiceDelay : 0);
        const size = this.ring.length;

        for (let i = 0; i < output.length; i++) {
            const raw = input !== undefined ? input[i] : 0;
            const sample = this.rnnoise !== null ? this.denoise(raw, i) : raw;

            this.ring[this.write] = sample;
            const delayed = this.ring[(this.write - delay + size) % size];
            this.write = (this.write + 1) % size;

            if (this.gain < this.target)
                this.gain = Math.min(this.target, this.gain + this.attackStep);
            else if (this.gain > this.target)
                this.gain = Math.max(this.target, this.gain - this.releaseStep);

            output[i] = delayed * this.gain;

            const magnitude = Math.abs(sample);
            if (magnitude > this.intervalPeak)
                this.intervalPeak = magnitude;

            if (++this.intervalFill === this.interval)
                this.endInterval(i);
        }

        // Kept alive until its chain closes, with or without a capture connected
        return !this.closed;
    }

    endInterval(frame) {
        const peak = Math.min(1, this.intervalPeak);
        this.intervalPeak = 0;
        this.intervalFill = 0;

        if (this.options !== null && this.decision !== null) {
            const peakDb = peak > 0 ? 20 * Math.log10(peak) : -Infinity;
            if (this.decision.onLevel(peakDb, this.now(frame))) {
                this.target = this.decision.isOpen ? 1 : 0;
                this.port.postMessage({ type: 'gate', open: this.decision.isOpen });
            }
        }

        this.reportPeak = Math.max(this.reportPeak, peak);
        if (++this.reportCount === LevelReport) {
            this.port.postMessage({ type: 'level', peak: this.reportPeak });
            this.reportPeak = 0;
            this.reportCount = 0;
        }
    }
}

function sameOptions(a, b) {
    if (a === null || b === null)
        return a === b;
    return a.thresholdDb === b.thresholdDb
        && a.isVoiceDetectionEnabled === b.isVoiceDetectionEnabled
        && a.isAdaptiveThresholdEnabled === b.isAdaptiveThresholdEnabled;
}

registerProcessor('flowrate-microphone', MicrophoneProcessor);
