// What the site the page is served from tells it, for main.js: the flowrate:// link after the # of the address (a
// login link of the control panel: /app/#login?host=…&code=…), the server the site belongs to (server.json, which a
// coordinator answers at /app and anyone hosting the files may put beside them), and a newer version of the client
// on the site (version.json of the build), offered as a reload.

// How often an open page asks the site for its version; also when the page is shown again, at most once a minute
const VERSION_CHECK_MS = 15 * 60 * 1000;
const VERSION_RECHECK_MS = 60 * 1000;

/** The link after the #, taken off the address so a reload does not open it again; null when there is none. */
export function takeLink() {
    const hash = location.hash.slice(1);
    if (!hash)
        return null;
    history.replaceState(null, '', location.pathname + location.search);
    // #login?…, as the panel writes it, or a whole flowrate://login?…
    return /^flowrate:/i.test(hash) ? hash : 'flowrate://' + hash;
}

async function fetchJson(name) {
    try {
        const response = await fetch(new URL(name, location.href), { cache: 'no-store' });
        return response.ok ? await response.json() : null;
    } catch {
        return null;
    }
}

/** A flowrate://connect link to the server of the site, from its server.json; null when it has none. */
export async function serverLink() {
    const server = await fetchJson('server.json');
    const host = typeof server?.host === 'string' ? server.host.trim() : '';
    if (!host)
        return null;
    const link = new URL('flowrate://connect');
    link.searchParams.set('host', host);
    if (Number.isInteger(server.port))
        link.searchParams.set('port', String(server.port));
    return link.href;
}

const texts = {
    en: ['A new version of FlowRate is available.', 'Reload'],
    ru: ['Доступна новая версия FlowRate.', 'Перезагрузить'],
    es: ['Hay una nueva versión de FlowRate.', 'Recargar'],
    ja: ['FlowRate の新しいバージョンがあります。', '再読み込み'],
    zh: ['FlowRate 有新版本可用。', '重新加载'],
};

/**
 * Watches the version of the site and offers a reload once it differs from the one the page was loaded with: the
 * server was updated, and with it the client it serves. A site without version.json is not watched.
 * @param beforeReload Called before the reload, to write what the page keeps.
 */
export async function watchVersion(beforeReload) {
    const loaded = (await fetchJson('version.json'))?.version;
    if (!loaded)
        return;

    let lastCheck = Date.now();
    let shown = false;
    const check = async () => {
        if (shown)
            return;
        lastCheck = Date.now();
        const current = (await fetchJson('version.json'))?.version;
        if (current && current !== loaded) {
            shown = true;
            showUpdate(beforeReload);
        }
    };

    setInterval(check, VERSION_CHECK_MS);
    document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'visible' && Date.now() - lastCheck > VERSION_RECHECK_MS)
            check();
    });
}

function showUpdate(beforeReload) {
    const language = (navigator.language || 'en').slice(0, 2);
    const [text, action] = texts[language] ?? texts.en;

    const bar = document.createElement('div');
    bar.className = 'update-bar';
    const label = document.createElement('span');
    label.textContent = text;
    const button = document.createElement('button');
    button.textContent = action;
    button.addEventListener('click', async () => {
        button.disabled = true;
        try {
            await beforeReload?.();
        } finally {
            location.reload();
        }
    });
    bar.append(label, button);
    document.body.append(bar);
}
