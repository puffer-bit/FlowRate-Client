// What the page shows of its own, which the browser captures and encodes itself: peer.js puts the tracks into the
// sections we send in, and no picture passes through .NET.
//
// - The screen, window or tab the user picks in the dialog of the browser (getDisplayMedia), with its sound where the
//   user shared it there. One pick at a time, as a system dialog holds one source: a new pick stops the one before.
// - A camera (getUserMedia), opened by .NET when it starts: its track comes a moment later, and the sections and the
//   preview that wait for it take it then.

// The captures by id: { id, kind: 'screen'|'camera', video, audio, ended, previews: Set<HTMLVideoElement> }
const captures = new Map();
let screen = null;
let nextId = 1;
let endedCallback = null;
let failedCallback = null;
const trackListeners = new Set();

// The cameras the browser lists, for .NET: [{ id, name }]; names come with the permission
let cameras = '[]';
let camerasCallback = null;

/** Tells .NET once the browser ended a capture itself, from its own "Stop sharing" bar or as a camera went away. */
export function onEnded(callback) {
    endedCallback = callback;
}

/** Tells .NET that a camera could not be opened: (id, message). */
export function onFailed(callback) {
    failedCallback = callback;
}

/** peer.js hears here when a capture got its track, to put it into the sections that wait for it. */
export function addTrackListener(listener) {
    trackListeners.add(listener);
    return () => trackListeners.delete(listener);
}

function add(kind, video, audio) {
    const capture = { id: String(nextId++), kind, video, audio, ended: false, previews: new Set() };
    captures.set(capture.id, capture);
    if (video !== null)
        watchEnd(capture, video);
    return capture;
}

function watchEnd(capture, video) {
    video.addEventListener('ended', () => {
        if (capture.ended)
            return;
        stop(capture);
        endedCallback?.(capture.id);
    });
}

function stop(capture) {
    capture.ended = true;
    captures.delete(capture.id);
    capture.video?.stop();
    capture.audio?.stop();
    if (screen === capture)
        screen = null;
}

/** Whether the page can capture the screen at all. */
export function canPick() {
    return typeof navigator.mediaDevices?.getDisplayMedia === 'function';
}

/**
 * Opens the dialog of the browser. Returns JSON { id, width, height, hasAudio }, or null when the user closed it;
 * throws with the message of the browser for anything else.
 */
export async function pick() {
    close();

    let stream;
    try {
        stream = await navigator.mediaDevices.getDisplayMedia({
            // The rate and the size are set once the share starts, from the choice of the dialog
            video: { frameRate: { ideal: 60 } },
            audio: { echoCancellation: false, noiseSuppression: false, autoGainControl: false },
            // Our own tab would show itself endlessly; the sound of the system where the browser has it
            selfBrowserSurface: 'exclude',
            systemAudio: 'include',
            surfaceSwitching: 'include',
        });
    } catch (error) {
        if (error?.name === 'NotAllowedError' || error?.name === 'AbortError')
            return null;
        throw new Error(`${error?.name ?? 'Error'}: ${error?.message ?? error}`);
    }

    const video = stream.getVideoTracks()[0];
    if (video === undefined) {
        stream.getTracks().forEach(track => track.stop());
        return null;
    }

    const capture = screen = add('screen', video, stream.getAudioTracks()[0] ?? null);
    const settings = video.getSettings();
    return JSON.stringify({ id: capture.id, width: settings.width ?? 0, height: settings.height ?? 0, hasAudio: capture.audio !== null });
}

/** Stops the picked screen, without telling .NET, which asked for it. */
export function close() {
    if (screen !== null)
        stop(screen);
}

/**
 * Opens a camera, "" for the one the browser chooses, no taller than <maxHeight> at no more than <framerate>.
 * Returns the id of its capture at once; the track comes once the browser gave it, or onFailed tells why not.
 */
export function openCamera(deviceId, maxHeight, framerate) {
    const capture = add('camera', null, null);
    const video = { height: { ideal: maxHeight, max: maxHeight }, frameRate: { ideal: framerate, max: framerate } };
    if (deviceId)
        video.deviceId = { exact: deviceId };

    navigator.mediaDevices.getUserMedia({ video, audio: false }).then(stream => {
        const track = stream.getVideoTracks()[0];
        if (capture.ended || track === undefined) {
            stream.getTracks().forEach(item => item.stop());
            return;
        }
        capture.video = track;
        track.contentHint = 'motion';
        watchEnd(capture, track);
        for (const element of capture.previews)
            element.srcObject = new MediaStream([track]);
        for (const listener of trackListeners)
            listener(capture.id);
        // The names of the cameras come with the permission
        refreshCameras();
    }, error => {
        if (capture.ended)
            return;
        stop(capture);
        failedCallback?.(capture.id, `${error?.name ?? 'Error'}: ${error?.message ?? error}`);
    });

    return capture.id;
}

/** Stops a capture .NET owns, a camera. */
export function closeCapture(id) {
    const capture = captures.get(id);
    if (capture !== undefined)
        stop(capture);
}

/** The video track of a capture, or null before it came or once it ended. */
export function videoTrack(id) {
    return captures.get(id)?.video ?? null;
}

/** The sound of a capture, or null without it. */
export function audioTrack(id) {
    return captures.get(id)?.audio ?? null;
}

/**
 * Sets what a screen share asks for: no taller than <maxHeight> (0 keeps the size of the source), no more than
 * <framerate> frames a second. Returns false when the capture ended already.
 */
export async function configure(id, maxHeight, framerate, isMotion) {
    const capture = captures.get(id);
    if (capture === undefined || capture.video === null)
        return false;

    // How the encoder of the browser spends the bits: sharp text, or a smooth rate
    capture.video.contentHint = isMotion ? 'motion' : 'detail';

    const constraints = { frameRate: { max: framerate } };
    if (maxHeight > 0)
        constraints.height = { max: maxHeight };

    try {
        await capture.video.applyConstraints(constraints);
    } catch (error) {
        // The browser keeps what it captures: the share goes on as it is
        console.warn(`[capture] constraints not applied: ${error?.message ?? error}`);
    }
    return !capture.ended;
}

/** Sends or holds the sound of a capture. */
export function setAudioEnabled(id, isEnabled) {
    const audio = audioTrack(id);
    if (audio !== null)
        audio.enabled = isEnabled;
}

/**
 * A <video> that plays a capture, for our own tile: placed by .NET as the ones of the streams we watch. A camera
 * without its track yet plays it once it comes.
 */
export function preview(id) {
    const capture = captures.get(id);
    if (capture === undefined)
        return null;

    const element = document.createElement('video');
    element.className = 'video-surface';
    element.muted = true;
    element.autoplay = true;
    element.playsInline = true;
    element.disablePictureInPicture = true;
    if (capture.video !== null)
        element.srcObject = new MediaStream([capture.video]);
    capture.previews.add(element);
    element.flowrateCapture = capture;
    document.body.appendChild(element);
    return element;
}

/** The size the capture plays at now, "1920x1080", or "" before it is known. */
export function sizeOf(element) {
    return element.videoWidth > 0 && element.videoHeight > 0 ? `${element.videoWidth}x${element.videoHeight}` : '';
}

/** Calls back with the new size whenever the picture changes its size, as a resized window does. */
export function watchSize(element, callback) {
    element.addEventListener('resize', () => {
        const size = sizeOf(element);
        if (size !== '')
            callback(size);
    });
}

export function removePreview(element) {
    element.flowrateCapture?.previews.delete(element);
    element.srcObject = null;
    element.remove();
}

/** Calls back with the cameras as JSON whenever the list changes; the list is read at once too. */
export function watchCameras(callback) {
    camerasCallback = callback;
    navigator.mediaDevices?.addEventListener?.('devicechange', () => refreshCameras());
    refreshCameras();
}

async function refreshCameras() {
    let devices = [];
    try {
        devices = await navigator.mediaDevices.enumerateDevices();
    } catch {
        // Read again with the next change
    }

    // Before the permission the browser hides the ids and the names: one entry, the camera it chooses itself
    const found = devices.filter(device => device.kind === 'videoinput')
        .map(device => ({ id: device.deviceId, name: device.label }));
    const named = found.filter(device => device.id !== '');
    const list = named.length > 0 ? named : found.length > 0 ? [{ id: '', name: '' }] : [];
    const json = JSON.stringify(list);

    if (json !== cameras) {
        cameras = json;
        camerasCallback?.(json);
    }
}
