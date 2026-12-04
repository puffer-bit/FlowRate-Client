// The decision of the voice gate, as VoiceGateDecision of Client.Core decides it: the same thresholds, hold
// and adaptive threshold, so the gate of the browser opens and closes where the one of the desktop does.
// It runs in the worklet of the microphone, on the audio thread, where C# is not. Times are milliseconds.
//
// Change both together: VoiceGateDecisionBrowserTests feeds the same readings to both and compares them.

export const HysteresisDb = 6;
export const MinHoldMs = 100;
export const MaxHoldMs = 400;
const HoldGrowth = 0.5;
export const AudioFloorDb = -100;
export const NoiseMarginDb = 12;
export const MaxAdaptiveRiseDb = 15;
const FloorRiseDbPerSecond = 2;
const FloorFallDbPerSecond = 18;
const OpenFloorRiseDbPerSecond = FloorRiseDbPerSecond / 2;
export const VoiceWindowMs = 50;
const MaxFloorStepMs = 100;

/** How long the gate holds after its last loud reading, having spoken for `spokenMs` since it opened. */
export function holdTimeFor(spokenMs) {
    return Math.min(Math.max(MinHoldMs + spokenMs * HoldGrowth, MinHoldMs), MaxHoldMs);
}

/**
 * @typedef {{ thresholdDb: number, isVoiceDetectionEnabled: boolean, isAdaptiveThresholdEnabled: boolean }} GateOptions
 */

export class VoiceGateDecision {
    /** @param {GateOptions} options */
    constructor(options, hasVoiceDetector = false) {
        this.options = options;
        this.hasVoiceDetector = hasVoiceDetector;
        this.floorDb = null;
        this.lastFloorReading = 0;
        this.lastLoud = null;
        this.lastVoice = null;
        this.lastSpeech = 0;
        this.openedAt = 0;
        this.isOpen = false;
    }

    get isVoiceDetectionActive() {
        return this.options.isVoiceDetectionEnabled && this.hasVoiceDetector;
    }

    get noiseFloorDb() {
        return this.options.isAdaptiveThresholdEnabled ? this.floorDb : null;
    }

    get effectiveThresholdDb() {
        const threshold = this.options.thresholdDb;
        const floor = this.noiseFloorDb;
        return floor === null
            ? threshold
            : Math.max(threshold, Math.min(floor + NoiseMarginDb, Math.min(threshold + MaxAdaptiveRiseDb, 0)));
    }

    /** @param {GateOptions} options */
    setOptions(options, now, isOpen) {
        if (options.isAdaptiveThresholdEnabled && !this.options.isAdaptiveThresholdEnabled)
            this.floorDb = null;

        this.options = options;
        this.lastSpeech = now;

        if (isOpen && !this.isOpen)
            this.openedAt = now;

        this.isOpen = isOpen;
    }

    /** Takes a reading of the loudness, the peak since the previous one in dBFS. Returns whether the gate changed. */
    onLevel(peakDb, now) {
        const peak = Math.max(peakDb, AudioFloorDb);
        const threshold = this.effectiveThresholdDb;

        if (peak >= (this.isOpen ? threshold - HysteresisDb : threshold))
            this.lastLoud = now;

        const isChanged = this.evaluate(now);

        if (this.options.isAdaptiveThresholdEnabled)
            this.followFloor(peak, now);

        return isChanged;
    }

    /** Takes a reading of the voice detector: the peak of what it let through since the previous one. */
    onVoice(peakDb, now) {
        if (!this.isVoiceDetectionActive)
            return false;

        if (peakDb > AudioFloorDb)
            this.lastVoice = now;

        return this.evaluate(now);
    }

    evaluate(now) {
        if (this.isRecent(this.lastLoud, now) && (!this.isVoiceDetectionActive || this.isRecent(this.lastVoice, now))) {
            this.lastSpeech = now;

            if (this.isOpen)
                return false;

            this.isOpen = true;
            this.openedAt = now;
            return true;
        }

        if (!this.isOpen || now - this.lastSpeech < holdTimeFor(this.lastSpeech - this.openedAt))
            return false;

        this.isOpen = false;
        return true;
    }

    isRecent(reading, now) {
        if (reading === null)
            return false;
        return this.isVoiceDetectionActive ? now - reading <= VoiceWindowMs : reading === now;
    }

    followFloor(peak, now) {
        if (this.floorDb === null) {
            this.floorDb = Math.min(peak, this.options.thresholdDb - NoiseMarginDb);
            this.lastFloorReading = now;
            return;
        }

        const seconds = Math.min(now - this.lastFloorReading, MaxFloorStepMs) / 1000;
        this.lastFloorReading = now;

        const rise = this.isOpen ? OpenFloorRiseDbPerSecond : FloorRiseDbPerSecond;
        const floor = this.floorDb;

        this.floorDb = peak > floor
            ? Math.min(peak, floor + rise * seconds)
            : Math.max(peak, floor - FloorFallDbPerSecond * seconds);
    }
}
