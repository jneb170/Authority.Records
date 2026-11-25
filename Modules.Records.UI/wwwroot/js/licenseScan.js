// licenseScan.js — captures a driver licence barcode scan from a keyboard-wedge scanner (or a paste)
// in a textarea, and hands the whole text to Blazor once, when the burst of keystrokes stops.
// The text is cleared from the box as soon as it is sent: it is personal data and is not kept.
// A wedge scanner types hundreds of characters in well under a second; a pause this long ends a scan.

const QUIET_MS = 350;
const MIN_LENGTH = 20;
const _state = new WeakMap();

function send(textarea) {
    const s = _state.get(textarea);
    if (!s) return;
    clearTimeout(s.timer);
    s.timer = null;
    const text = textarea.value;
    if (!text || text.trim().length < MIN_LENGTH) return;
    textarea.value = '';
    s.dotnetRef.invokeMethodAsync('OnScanCaptured', text);
}

export function attach(textarea, dotnetRef) {
    if (!textarea || _state.has(textarea)) return;
    const s = { dotnetRef, timer: null };
    s.onInput = () => {
        clearTimeout(s.timer);
        s.timer = setTimeout(() => send(textarea), QUIET_MS);
    };
    textarea.addEventListener('input', s.onInput);
    _state.set(textarea, s);
}

// "Read scan" button: send what is in the box now, without waiting, however short.
export function readNow(textarea) {
    const s = _state.get(textarea);
    if (!s) return false;
    clearTimeout(s.timer);
    s.timer = null;
    const text = textarea.value;
    if (!text || text.trim().length === 0) return false;
    textarea.value = '';
    s.dotnetRef.invokeMethodAsync('OnScanCaptured', text);
    return true;
}

export function clear(textarea) {
    if (textarea) textarea.value = '';
}

export function focus(textarea) {
    if (textarea) textarea.focus();
}

export function detach(textarea) {
    const s = textarea && _state.get(textarea);
    if (!s) return;
    clearTimeout(s.timer);
    textarea.removeEventListener('input', s.onInput);
    _state.delete(textarea);
}
