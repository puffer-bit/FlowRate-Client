// The keyring of the page, for Platform/BrowserSecureStorage.cs: each secret is encrypted with AES-GCM by a key
// the page made and cannot read back (not extractable), kept in IndexedDB beside the secrets. As the keyring of a
// system, it keeps the secrets out of the database file, which is plain unless the user gives it a password.

const DATABASE_NAME = 'flowrate-secrets';
const STORE_NAME = 'secrets';
const KEY_ID = 'key';
const SECRET_PREFIX = 'secret:';

let database = null;
let key = null;

export function isAvailable() {
    return !!(globalThis.crypto?.subtle && globalThis.indexedDB);
}

function openDatabase() {
    database ??= new Promise((resolve, reject) => {
        const request = indexedDB.open(DATABASE_NAME, 1);
        request.onupgradeneeded = () => request.result.createObjectStore(STORE_NAME);
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
    });
    return database;
}

async function run(mode, action) {
    const db = await openDatabase();
    return await new Promise((resolve, reject) => {
        const transaction = db.transaction(STORE_NAME, mode);
        const request = action(transaction.objectStore(STORE_NAME));
        transaction.oncomplete = () => resolve(request?.result);
        transaction.onerror = transaction.onabort = () => reject(transaction.error);
    });
}

function getKey() {
    key ??= (async () => {
        const kept = await run('readonly', store => store.get(KEY_ID));
        if (kept)
            return kept;
        const made = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
        await run('readwrite', store => store.put(made, KEY_ID));
        return made;
    })();
    // A failure is not kept: the next call tries again
    key.catch(() => key = null);
    return key;
}

export async function save(name, value) {
    const iv = crypto.getRandomValues(new Uint8Array(12));
    const data = await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, await getKey(), new TextEncoder().encode(value));
    await run('readwrite', store => store.put({ iv, data }, SECRET_PREFIX + name));
}

/** The secret, or null when there is none; throws when it cannot be read, as when the key was lost. */
export async function load(name) {
    const entry = await run('readonly', store => store.get(SECRET_PREFIX + name));
    if (!entry)
        return null;
    const data = await crypto.subtle.decrypt({ name: 'AES-GCM', iv: entry.iv }, await getKey(), entry.data);
    return new TextDecoder().decode(data);
}

export async function remove(name) {
    await run('readwrite', store => store.delete(SECRET_PREFIX + name));
}
