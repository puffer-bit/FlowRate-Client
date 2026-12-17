// The data folder of the page. /flowrate is an IDBFS mount: the files live in memory, as in MEMFS, and are copied
// to IndexedDB a moment after they change and when the page is hidden or left. Only one tab owns them: another
// tab shows a screen that can take them over. main.js runs it before the application; Platform/BrowserStorage.cs
// imports the same module for the flush before a reload and for the quota.

import { getTexts } from './texts.js';

const DATA_DIRECTORY = '/flowrate';
const LOCK_NAME = 'flowrate-storage';
const CHANNEL_NAME = 'flowrate-storage';
// Set by a tab that gave its data away, read by it after its reload: it shows the screen instead of starting
const YIELDED_KEY = 'flowrate-yielded';
// A change is written this long after it, so a burst of writes is written once
const FLUSH_DELAY_MS = 2000;
// How long the tab that owns the data has to write it and let go before it is taken anyway
const TAKEOVER_TIMEOUT_MS = 5000;

let fs = null;
let isDirty = false;
let flushTimer = 0;
let flushing = null;
let channel = null;
let yielding = false;

// ---- One tab

function holdLock(options) {
    return new Promise((resolve, reject) => {
        navigator.locks.request(LOCK_NAME, options, lock => {
            if (!lock) {
                resolve(false);
                return undefined;
            }
            resolve(true);
            // Held for the life of the page
            return new Promise(() => {});
        }).catch(error => {
            // Taken over by another tab with steal: this page must not write anymore
            if (error?.name === 'AbortError' && fs)
                yieldAndReload();
            else
                reject(error);
        });
    });
}

/** Owns the data when no other tab does. Without Web Locks (an insecure page) every tab owns it. */
export async function acquire() {
    if (!navigator.locks)
        return true;
    if (sessionStorage.getItem(YIELDED_KEY)) {
        sessionStorage.removeItem(YIELDED_KEY);
        return false;
    }
    return await holdLock({ ifAvailable: true });
}

/** Asks the tab that owns the data to write it and let go, and owns it then; takes it if that tab is stuck. */
async function takeOver() {
    const request = new BroadcastChannel(CHANNEL_NAME);
    request.postMessage({ type: 'yield' });
    request.close();

    const waiting = new AbortController();
    const timeout = setTimeout(() => waiting.abort(), TAKEOVER_TIMEOUT_MS);
    try {
        await holdLock({ signal: waiting.signal });
    } catch (error) {
        if (error?.name !== 'AbortError')
            throw error;
        await holdLock({ steal: true });
    } finally {
        clearTimeout(timeout);
    }
}

async function yieldAndReload() {
    // Asked by the channel and then by the stolen lock, as when the write takes longer than the other tab waits
    if (yielding)
        return;
    yielding = true;
    await flush();
    fs = null;
    sessionStorage.setItem(YIELDED_KEY, '1');
    location.reload();
}

/** The screen of a tab that does not own the data; resolves once the user took the data over. */
export function showBlocked() {
    const { blockedTitle: title, blockedText: text, blockedAction: action } = getTexts();

    const screen = document.createElement('div');
    screen.className = 'blocked-screen';
    const heading = document.createElement('h1');
    heading.textContent = title;
    const paragraph = document.createElement('p');
    paragraph.textContent = text;
    const button = document.createElement('button');
    button.textContent = action;
    screen.append(heading, paragraph, button);
    document.body.append(screen);

    return new Promise((resolve, reject) => {
        button.addEventListener('click', async () => {
            button.disabled = true;
            try {
                await takeOver();
                screen.remove();
                resolve();
            } catch (error) {
                reject(error);
            }
        });
    });
}

// ---- The data folder

function syncfs(populate) {
    return new Promise((resolve, reject) => fs.syncfs(populate, error => error ? reject(error) : resolve()));
}

/** Mounts the data folder over IndexedDB and reads what was kept, before the application starts. */
export async function mount(module) {
    const FS = module.FS;
    try {
        FS.mkdirTree(DATA_DIRECTORY);
        FS.mount(FS.filesystems.IDBFS, {}, DATA_DIRECTORY);
        fs = FS;
        await syncfs(true);
    } catch (error) {
        // No IndexedDB, as in some private windows: the data lives in memory and is gone on reload
        console.warn('FlowRate: the data folder is not kept, IndexedDB is unavailable', error);
        fs = null;
        return;
    }

    watchChanges(FS);
    addEventListener('pagehide', () => flush());
    document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'hidden')
            flush();
    });

    channel = new BroadcastChannel(CHANNEL_NAME);
    channel.addEventListener('message', event => {
        if (event.data?.type === 'yield' && fs)
            yieldAndReload();
    });

    // Asked once: kept data is then cleared by the browser only when the user clears it
    navigator.storage?.persist?.().catch(() => {});
}

// Every change of a file passes one of these: the native code and .NET reach the files through them
function watchChanges(FS) {
    const write = FS.write;
    FS.write = function (stream, ...rest) {
        const written = write.call(this, stream, ...rest);
        if (isInDataDirectory(stream))
            markDirty();
        return written;
    };

    for (const name of ['unlink', 'rename', 'rmdir', 'mkdir', 'truncate', 'ftruncate']) {
        const original = FS[name];
        if (typeof original !== 'function')
            continue;
        FS[name] = function (...args) {
            const result = original.apply(this, args);
            // A path or an open stream, as each of them takes; rename also moves into the folder
            if (args.some(isInDataDirectory))
                markDirty();
            return result;
        };
    }
}

function isInDataDirectory(argument) {
    const path = typeof argument === 'string' ? argument : argument?.path;
    return typeof path === 'string' && (path === DATA_DIRECTORY || path.startsWith(DATA_DIRECTORY + '/'));
}

function markDirty() {
    isDirty = true;
    if (!flushTimer)
        flushTimer = setTimeout(() => {
            flushTimer = 0;
            flush();
        }, FLUSH_DELAY_MS);
}

/**
 * Writes what changed to IndexedDB. The copy is taken in one go on the thread of the page, so a database file
 * and its journal are copied together; a transaction still open then is rolled back on the next start.
 */
export async function flush() {
    while (flushing)
        await flushing;
    if (!fs || !isDirty)
        return;

    isDirty = false;
    flushing = syncfs(false)
        .catch(error => {
            isDirty = true;
            console.warn('FlowRate: could not write the data folder', error);
        })
        .finally(() => flushing = null);
    await flushing;
}

/** What the data of the site takes and may take, as JSON; null where the browser does not tell. */
export async function estimate() {
    if (!navigator.storage?.estimate)
        return null;
    const { usage, quota } = await navigator.storage.estimate();
    const persisted = await navigator.storage.persisted?.() ?? false;
    return JSON.stringify({ usage: usage ?? 0, quota: quota ?? 0, persisted });
}
