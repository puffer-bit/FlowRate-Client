// The microphone after its input volume, on the audio thread: measures it, decides the voice gate and lets
// the sound through it, as VoiceGate of Client.GStreamer does on the desktop. Here the timing of the gate
// does not depend on the one thread of the page, which .NET and the interface keep busy.
//
// Messages in:  { type: 'gate', options: GateOptions | null }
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

        // The ring of the pre-roll: one block more than the delay, so a read never meets the write
        this.ring = new Float32Array(this.preRoll + 256);
        this.write = 0;

        this.options = null;
        this.decision = null;
        this.gain = 1;
        this.target = 1;

        this.intervalPeak = 0;
        this.intervalFill = 0;
        this.reportPeak = 0;
        this.reportCount = 0;

        this.closed = false;
        this.port.onmessage = event => this.receive(event.data);
    }

    receive(message) {
        if (message?.type === 'close') {
            this.closed = true;
            return;
        }

        if (message?.type !== 'gate')
            return;

        const options = message.options ?? null;
        if (sameOptions(options, this.options))
            return;

        this.options = options;

        if (options === null) {
            this.target = 1;
            return;
        }

        const now = this.now(0);
        // The valve is open while the gate is off: an open gate first waits out its hold
        const isOpen = this.target === 1;
        this.decision ??= new VoiceGateDecision(options);
        this.decision.setOptions(options, now, isOpen);
    }

    now(frame) {
        return (currentFrame + frame) / sampleRate * 1000;
    }

    process(inputs, outputs) {
        const input = inputs[0]?.[0];
        const output = outputs[0][0];
        const delay = this.options === null ? 0 : this.preRoll;
        const size = this.ring.length;

        for (let i = 0; i < output.length; i++) {
            const sample = input !== undefined ? input[i] : 0;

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
