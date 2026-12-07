// Column filter state + data export download, persisted in localStorage.
globalThis.habitinatorGetColumnFilterState = function (key) {
    try {
        const raw = window.localStorage.getItem(key);
        return raw ? JSON.parse(raw) : null;
    } catch {
        return null;
    }
};

globalThis.habitinatorSetColumnFilterState = function (key, value) {
    try {
        if (value === null || value === undefined) {
            window.localStorage.removeItem(key);
        } else {
            window.localStorage.setItem(key, JSON.stringify(value));
        }
        return true;
    } catch {
        return false;
    }
};

// Downloads a text payload as a file. Returns false when the environment does not
// support programmatic downloads, such as the MAUI WebView, so callers can fall back.
globalThis.habitinatorDownloadText = function (fileName, mimeType, text) {
    try {
        const blob = new Blob([text], { type: mimeType });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = fileName;
        a.style.display = 'none';
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(function () { URL.revokeObjectURL(url); }, 0);
        return true;
    } catch {
        return false;
    }
};

globalThis.habitinatorDownloadJson = function (fileName, jsonText) {
    return globalThis.habitinatorDownloadText(fileName, 'application/json', jsonText);
};

// Downloads a binary payload encoded as base64 for the ZIP export bundle.
globalThis.habitinatorDownloadBase64 = function (fileName, mimeType, base64Text) {
    try {
        const binary = globalThis.atob(base64Text);
        const bytes = new Uint8Array(binary.length);
        for (let i = 0; i < binary.length; i++) {
            bytes[i] = binary.codePointAt(i);
        }
        const blob = new Blob([bytes], { type: mimeType });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = fileName;
        a.style.display = 'none';
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(function () { URL.revokeObjectURL(url); }, 0);
        return true;
    } catch {
        return false;
    }
};

// Scrolls a message list to the bottom. CSP-safe replacement for eval-based scrolling.
globalThis.habitinatorScrollToBottom = function (elementId) {
    try {
        const el = document.getElementById(elementId);
        if (!el) {
            return false;
        }
        const behavior = globalThis.matchMedia?.('(prefers-reduced-motion: reduce)')?.matches
            ? 'auto'
            : 'smooth';
        el.scrollTo({ top: el.scrollHeight, behavior: behavior });
        return true;
    } catch {
        return false;
    }
};

globalThis.habitinatorCopyText = async function (text) {
    const value = (text === null || text === undefined) ? '' : String(text);
    try {
        if (navigator.clipboard?.writeText) {
            await navigator.clipboard.writeText(value);
            return true;
        }
    } catch {
        // fall through to the execCommand path
    }
    try {
        const ta = document.createElement('textarea');
        ta.value = value;
        ta.setAttribute('readonly', '');
        ta.style.position = 'fixed';
        ta.style.top = '0';
        ta.style.left = '0';
        ta.style.opacity = '0';
        document.body.appendChild(ta);
        ta.focus({ preventScroll: true });
        ta.select();
        try { ta.setSelectionRange(0, ta.value.length); } catch { /* older engines */ }
        const ok = document.execCommand('copy'); // NOSONAR: legacy fallback when the Clipboard API is unavailable
        ta.remove();
        return ok;
    } catch {
        return false;
    }
};
