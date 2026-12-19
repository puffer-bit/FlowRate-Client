// The texts of the screens the page draws itself, around the application: storage.js (another tab owns the data)
// and site.js (a newer version). They speak the language the application was last set to, which
// Platform/BrowserLanguageService.cs keeps in localStorage, else the one of the browser.

const LANGUAGE_KEY = 'flowrate-language';

const texts = {
    en: {
        blockedTitle: 'FlowRate is open in another tab',
        blockedText: 'Only one tab can use the app at a time.',
        blockedAction: 'Use here',
        updateText: 'A new version of FlowRate is available.',
        updateAction: 'Reload',
    },
    ru: {
        blockedTitle: 'FlowRate открыт в другой вкладке',
        blockedText: 'Приложением может пользоваться только одна вкладка.',
        blockedAction: 'Открыть здесь',
        updateText: 'Доступна новая версия FlowRate.',
        updateAction: 'Перезагрузить',
    },
    es: {
        blockedTitle: 'FlowRate está abierto en otra pestaña',
        blockedText: 'Solo una pestaña puede usar la aplicación a la vez.',
        blockedAction: 'Usar aquí',
        updateText: 'Hay una nueva versión de FlowRate.',
        updateAction: 'Recargar',
    },
    ja: {
        blockedTitle: 'FlowRate は別のタブで開かれています',
        blockedText: 'アプリを使えるのは一度に 1 つのタブだけです。',
        blockedAction: 'ここで使う',
        updateText: 'FlowRate の新しいバージョンがあります。',
        updateAction: '再読み込み',
    },
    zh: {
        blockedTitle: 'FlowRate 已在另一个标签页中打开',
        blockedText: '同一时间只能有一个标签页使用应用。',
        blockedAction: '在此使用',
        updateText: 'FlowRate 有新版本可用。',
        updateAction: '重新加载',
    },
};

function language() {
    let saved = null;
    try {
        saved = localStorage.getItem(LANGUAGE_KEY);
    } catch {
        // No localStorage, as in some private windows: the language of the browser
    }
    return saved || (navigator.language || 'en').slice(0, 2).toLowerCase();
}

/** The texts in the language of the application, or English when it has none of them. */
export function getTexts() {
    return texts[language()] ?? texts.en;
}

/** Keeps the language the application was set to; null forgets it, so the browser decides again. */
export function setLanguage(code) {
    try {
        if (code)
            localStorage.setItem(LANGUAGE_KEY, code);
        else
            localStorage.removeItem(LANGUAGE_KEY);
    } catch {
        // Not kept: the screens follow the browser
    }
}
