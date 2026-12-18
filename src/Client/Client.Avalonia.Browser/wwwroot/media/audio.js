// The audio of the page: its one AudioContext, the devices, the output the voices play to, the chain every
// microphone goes through, the microphone test and the interface sounds. peer.js takes the voices and the
// microphone of a session from here.

// What BrowserMicrophoneTester passes as the kind of a callback
const TestEvent = {
    level: 0,
    gate: 1,
    failed: 2,
};

// The test plays back what the others would hear about as late as they would, as the desktop one does
const LoopbackDelay = 1;

let context = null;
let voices = null;
let devicesCallback = null;
let lastDevices = '';
let outputDevice = null;
// The compiled RNNoise, given to every chain; null where it did not load
let rnnoiseModule = null;

/** The one audio context of the page; it starts on the first gesture where the browser holds it. */
export function audioContext() {
    if (context !== null)
        return context;

    // 48 kHz, the rate of RNNoise and of Opus: the browser converts the devices to it
    context = new AudioContext({ latencyHint: 'interactive', sampleRate: 48000 });
    voices = context.createGain();
    voices.connect(context.destination);

    const resume = () => {
        if (context.state === 'suspended')
            context.resume().catch(() => { });
    };
    for (const name of ['pointerdown', 'keydown', 'touchend'])
        document.addEventListener(name, resume, { capture: true });
    resume();
    return context;
}

/** Where the voices play: through the output volume, to the output device. */
export function voiceOutput() {
    audioContext();
    return voices;
}

export function describeError(error) {
    return `${error?.name ?? 'Error'}: ${error?.message ?? error}`;
}

/**
 * Loads the worklet of the microphone and starts watching the devices. Once, before any session or test:
 * a chain cannot be made before its worklet is loaded.
 */
export async function init(onDevices) {
    const ctx = audioContext();
    await ctx.audioWorklet.addModule(new URL('./microphone-processor.js', import.meta.url));
    rnnoiseModule = await loadRnnoise();

    devicesCallback = onDevices;
    if (navigator.mediaDevices === undefined)
        return;

    navigator.mediaDevices.addEventListener('devicechange', () => refreshDevices());

    // The labels of the devices come with the permission, which may be given or taken back in the address bar
    try {
        const status = await navigator.permissions.query({ name: 'microphone' });
        status.addEventListener('change', () => refreshDevices());
    } catch {
        // Not every browser can be asked about the microphone
    }

    await refreshDevices();
}

// The devices of a kind, without the entries Chrome adds for the default and communication device; the one
// the system uses by default marked. Without the permission the browser gives no ids, so no devices
function listDevices(devices, kind) {
    const all = devices.filter(device => device.kind === kind && device.deviceId !== '');
    const named = all.find(device => device.deviceId === 'default');
    const real = all.filter(device => device.deviceId !== 'default' && device.deviceId !== 'communications');

    // Chrome names the default "Default - <device>"; Firefox lists the default device first
    let defaultDevice = named === undefined ? real[0] : real.find(device => device.label !== '' && named.label.endsWith(device.label));
    defaultDevice ??= named === undefined ? undefined : real.find(device => device.groupId === named.groupId);

    return real.map((device, index) => ({
        id: device.deviceId,
        name: device.label !== '' ? device.label : `${kind === 'audioinput' ? 'Microphone' : 'Output'} ${index + 1}`,
        isDefault: device === defaultDevice,
    }));
}

export async function refreshDevices() {
    let devices = [];
    try {
        devices = await navigator.mediaDevices.enumerateDevices();
    } catch {
        // Read again with the next change
    }

    const inputs = listDevices(devices, 'audioinput');
    const outputs = listDevices(devices, 'audiooutput');
    const hasAccess = devices.some(device => device.kind === 'audioinput' && device.label !== '');

    applyOutputDevice(outputs);

    const json = JSON.stringify({ inputs, outputs, hasAccess });
    if (json === lastDevices || devicesCallback === null)
        return;

    lastDevices = json;
    devicesCallback(json);
}

/** Asks for the microphone once, for the names of the devices. Returns the error, or '' when given. */
export async function requestAccess() {
    try {
        const stream = await navigator.mediaDevices.getUserMedia({ audio: true, video: false });
        stream.getTracks().forEach(track => track.stop());
        return '';
    } catch (error) {
        return describeError(error);
    } finally {
        await refreshDevices();
    }
}

// RNNoise, see Build/rnnoise: compiled here once and handed to the worklet of every chain. Without it the
// browser keeps its own suppressor and the gate goes by the level alone
async function loadRnnoise() {
    try {
        const response = await fetch(new URL('./rnnoise.wasm', import.meta.url));
        if (!response.ok)
            throw new Error(`HTTP ${response.status}`);
        return await WebAssembly.compile(await response.arrayBuffer());
    } catch (error) {
        console.warn(`FlowRate: RNNoise did not load, the noise suppression of the browser is used: ${describeError(error)}`);
        return null;
    }
}

/** Whether RNNoise loaded: its levels of noise suppression and voice detection are offered then. */
export function hasRnnoise() {
    return rnnoiseModule !== null;
}

// The levels of NoiseSuppressionLevel in Client.Core: Off, Low..VeryHigh, Neural, NeuralAndWebRtc. The browser
// has one suppressor of its own, on or off, for the levels between; RNNoise for the neural ones
const NoiseSuppression = { off: 0, neural: 5, neuralAndWebRtc: 6 };

/** What a level of noise suppression turns on: the suppressor of the browser, RNNoise or both. */
export function noiseSuppressionOf(level) {
    const neural = rnnoiseModule !== null && (level === NoiseSuppression.neural || level === NoiseSuppression.neuralAndWebRtc);
    const browser = level !== NoiseSuppression.off && (!neural || level === NoiseSuppression.neuralAndWebRtc);
    return { browser, neural };
}

/** Whether the voices can be sent to another device than the default one: Chrome can, Firefox cannot. */
export function canChooseOutput() {
    return typeof AudioContext.prototype.setSinkId === 'function';
}

export function setOutputDevice(deviceId) {
    outputDevice = deviceId || null;
    applyOutputDevice(null);
}

// The chosen device while it is there, the default one while it is not
function applyOutputDevice(outputs) {
    if (!canChooseOutput())
        return;

    const ctx = audioContext();
    const isConnected = outputDevice !== null && (outputs === null || outputs.some(device => device.id === outputDevice));
    const sink = isConnected ? outputDevice : '';

    if (ctx.sinkId === sink)
        return;

    ctx.setSinkId(sink).catch(error => console.warn(`The output device was not set: ${describeError(error)}`));
}

export function setOutputVolume(volume) {
    const ctx = audioContext();
    voices.gain.setTargetAtTime(volume, ctx.currentTime, 0.01);
}

/**
 * Captures a microphone. A saved device that is not there any more, as in another browser or unplugged,
 * gives the default one instead of none.
 */
export async function openMicrophone(deviceId, noiseSuppression, echoCancellation, autoGainControl) {
    const audio = { noiseSuppression, echoCancellation, autoGainControl, channelCount: 1 };

    try {
        if (!deviceId)
            return await navigator.mediaDevices.getUserMedia({ audio, video: false });

        try {
            return await navigator.mediaDevices.getUserMedia({ audio: { ...audio, deviceId: { exact: deviceId } }, video: false });
        } catch (error) {
            if (error?.name !== 'OverconstrainedError' && error?.name !== 'NotFoundError')
                throw error;

            console.warn(`The microphone ${deviceId} is not there, the default one is used: ${describeError(error)}`);
            return await navigator.mediaDevices.getUserMedia({ audio, video: false });
        }
    } finally {
        // A capture brings the permission, and with it the names of the devices
        refreshDevices();
    }
}

/**
 * A microphone after its input volume, through the worklet: its level, its voice gate and the sound that
 * passes the gate at `output`.
 */
export class MicrophoneChain {
    constructor(onLevel, onGate) {
        this.ctx = audioContext();
        this.volume = this.ctx.createGain();
        this.node = new AudioWorkletNode(this.ctx, 'flowrate-microphone', {
            numberOfInputs: 1,
            numberOfOutputs: 1,
            outputChannelCount: [1],
            channelCount: 1,
            channelCountMode: 'explicit',
            channelInterpretation: 'speakers',
        });
        this.volume.connect(this.node);
        this.node.port.onmessage = event => {
            const message = event.data;
            if (message.type === 'level')
                onLevel(message.peak);
            else if (message.type === 'gate')
                onGate(message.open);
            else if (message.type === 'rnnoiseFailed')
                console.warn(`FlowRate: RNNoise failed in the worklet, the sound goes without it: ${message.error}`);
        };
        if (rnnoiseModule !== null)
            this.node.port.postMessage({ type: 'rnnoise', module: rnnoiseModule });

        this.stream = null;
        this.source = null;
    }

    get output() {
        return this.node;
    }

    get hasCapture() {
        return this.stream !== null;
    }

    /** Takes the capture over; the chain stops its tracks when it lets it go. */
    attach(stream, onEnded) {
        this.detach();
        this.stream = stream;
        this.source = this.ctx.createMediaStreamSource(stream);
        this.source.connect(this.volume);

        // The device was unplugged or taken by the system
        for (const track of stream.getAudioTracks())
            track.addEventListener('ended', () => {
                if (this.stream === stream)
                    onEnded();
            });
    }

    detach() {
        if (this.source !== null)
            this.source.disconnect();
        if (this.stream !== null)
            this.stream.getTracks().forEach(track => track.stop());
        this.source = null;
        this.stream = null;
    }

    setVolume(volume) {
        this.volume.gain.setTargetAtTime(volume, this.ctx.currentTime, 0.01);
    }

    /** Whether RNNoise takes the noise out of the sound; the gate may still use it to detect the voice. */
    setDenoise(isEnabled) {
        this.node.port.postMessage({ type: 'denoise', enabled: isEnabled });
    }

    /** null turns the gate off and lets everything through. */
    setGate(options) {
        this.node.port.postMessage({ type: 'gate', options });
    }

    close() {
        this.detach();
        this.volume.disconnect();
        this.node.disconnect();
        this.node.port.onmessage = null;
        this.node.port.postMessage({ type: 'close' });
        this.node.port.close();
    }
}

/** The options of the gate as the worklet takes them, from what C# passes: NaN for no gate. */
export function gateOptions(thresholdDb, isVoiceDetectionEnabled, isAdaptiveThresholdEnabled) {
    return Number.isNaN(thresholdDb)
        ? null
        : { thresholdDb, isVoiceDetectionEnabled, isAdaptiveThresholdEnabled };
}

/**
 * The microphone test of the settings: the chain of a session, its level and gate shown, and what passes
 * the gate played back a second late when asked.
 */
class MicrophoneTest {
    constructor(callback) {
        this.callback = callback;
        this.request = 0;
        this.chain = null;
        this.delay = null;
        this.loopback = null;
        this.isRunning = false;
    }

    emit(kind, text) {
        if (this.isRunning)
            this.callback(kind, text ?? '');
    }

    async start(deviceId, volume, isLoopbackEnabled, noiseSuppression, echoCancellation, autoGainControl, gate) {
        this.stop();
        this.isRunning = true;
        const request = ++this.request;

        const ctx = audioContext();
        this.chain = new MicrophoneChain(peak => this.emit(TestEvent.level, String(peak)),
            isOpen => this.emit(TestEvent.gate, isOpen ? '1' : '0'));
        this.chain.setVolume(volume);
        this.chain.setGate(gate);
        const suppression = noiseSuppressionOf(noiseSuppression);
        this.chain.setDenoise(suppression.neural);

        // Always connected to the output, so the worklet keeps running with the loopback off
        this.delay = ctx.createDelay(LoopbackDelay);
        this.delay.delayTime.value = LoopbackDelay;
        this.loopback = ctx.createGain();
        this.loopback.gain.value = isLoopbackEnabled ? 1 : 0;
        this.chain.output.connect(this.delay);
        this.delay.connect(this.loopback);
        this.loopback.connect(voiceOutput());

        let stream;
        try {
            stream = await openMicrophone(deviceId, suppression.browser, echoCancellation, autoGainControl);
        } catch (error) {
            if (request === this.request)
                this.fail(describeError(error));
            return;
        }

        if (request !== this.request) {
            stream.getTracks().forEach(track => track.stop());
            return;
        }

        this.chain.attach(stream, () => this.fail('NotFoundError: the microphone was disconnected'));
    }

    fail(error) {
        this.emit(TestEvent.failed, error);
        this.stop();
    }

    stop() {
        this.request++;
        this.isRunning = false;

        if (this.chain !== null)
            this.chain.close();
        if (this.delay !== null)
            this.delay.disconnect();
        if (this.loopback !== null)
            this.loopback.disconnect();

        this.chain = null;
        this.delay = null;
        this.loopback = null;
    }

    setVolume(volume) {
        this.chain?.setVolume(volume);
    }

    setLoopbackEnabled(isEnabled) {
        if (this.loopback !== null)
            this.loopback.gain.setTargetAtTime(isEnabled ? 1 : 0, this.loopback.context.currentTime, 0.01);
    }

    setGate(gate) {
        this.chain?.setGate(gate);
    }
}

// What BrowserMicrophoneTester imports

export function createTest(callback) {
    return new MicrophoneTest(callback);
}

// noiseSuppression is a level of NoiseSuppressionLevel, see noiseSuppressionOf
export function startTest(test, deviceId, volume, isLoopbackEnabled, noiseSuppression, echoCancellation, autoGainControl,
    thresholdDb, isVoiceDetectionEnabled, isAdaptiveThresholdEnabled) {
    test.start(deviceId, volume, isLoopbackEnabled, noiseSuppression, echoCancellation, autoGainControl,
        gateOptions(thresholdDb, isVoiceDetectionEnabled, isAdaptiveThresholdEnabled));
}

export function stopTest(test) {
    test.stop();
}

export function setTestVolume(test, volume) {
    test.setVolume(volume);
}

export function setTestLoopback(test, isEnabled) {
    test.setLoopbackEnabled(isEnabled);
}

export function setTestGate(test, thresholdDb, isVoiceDetectionEnabled, isAdaptiveThresholdEnabled) {
    test.setGate(gateOptions(thresholdDb, isVoiceDetectionEnabled, isAdaptiveThresholdEnabled));
}

// The interface sounds: one buffer per clip, played straight to the output device, past the volume of the
// voices, as the desktop plays them apart from the voices

const sounds = new Map();

/** Keeps a clip of interleaved 16-bit samples, copied out of the memory of .NET at once. */
export function loadSound(id, pcm, channels, sampleRate) {
    const bytes = pcm.slice();
    const ctx = audioContext();
    const frames = Math.floor(bytes.length / 2 / channels);
    if (frames === 0)
        return;

    const buffer = ctx.createBuffer(channels, frames, sampleRate);
    const samples = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);

    for (let channel = 0; channel < channels; channel++) {
        const data = buffer.getChannelData(channel);
        for (let frame = 0; frame < frames; frame++)
            data[frame] = samples.getInt16((frame * channels + channel) * 2, true) / 32768;
    }

    sounds.set(id, { buffer, playing: new Set() });
}

export function hasSound(id) {
    return sounds.has(id);
}

export function playSound(id, volume) {
    const sound = sounds.get(id);
    const ctx = audioContext();

    // Before the first gesture the page may not play: a sound held back until then would come late
    if (sound === undefined || ctx.state !== 'running')
        return;

    const source = ctx.createBufferSource();
    source.buffer = sound.buffer;
    const gain = ctx.createGain();
    gain.gain.value = volume;
    source.connect(gain);
    gain.connect(ctx.destination);

    source.addEventListener('ended', () => {
        sound.playing.delete(source);
        gain.disconnect();
    });
    sound.playing.add(source);
    source.start();
}

export function stopSound(id) {
    const sound = sounds.get(id);
    if (sound === undefined)
        return;

    for (const source of sound.playing) {
        try {
            source.stop();
        } catch {
            // Already ended
        }
    }
}

export function releaseSound(id) {
    stopSound(id);
    sounds.delete(id);
}
