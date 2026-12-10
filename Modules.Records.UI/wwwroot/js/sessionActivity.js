// The classic pages' part of the idle lock (roadmap 1.5 PR 3a, D4, D5; the owner's ruling on #655): their final behaviour.
// The user's input (a key, a pointer pressed or moved, the wheel, a touch) is reported to the server at most once a minute,
// so typing a narrative keeps the session unlocked; and the page leaves for /account/unlock once the session has locked,
// its unsaved work lost. A file, not an inline script: the CSP forbids those.
//
// The server decides the lock; the page only follows. It times the lock from the server's clock (its offset to nowUtc
// from GET /api/v1/auth/session), never the workstation's, and decides again whenever it is shown (visibilitychange,
// pageshow, focus): a hidden tab's timers slow, a sleeping laptop's stop, and a page restored from the back-forward cache
// runs none, while the circuit's own timer (SessionLockHandler.razor) cannot reach a browser that slept. First from what it
// holds (hiding at once when the lock time has passed), then by asking the server, which decides whether it leaves.

const ActivityIntervalMs = 60_000;
const AuthApi = '/api/v1/auth';
const UnlockPath = '/account/unlock';

let _running = false;
let _listeners = [];
let _lastReportedAt = 0;
let _reporting = false;
let _offsetMs = 0;       // server time minus this browser's
let _lockAtMs = null;    // the lock time, in server milliseconds
let _timer = null;
let _antiforgery = null; // { headerName, requestToken }

function serverNow() {
    return Date.now() + _offsetMs;
}

let _leaving = false;     // on its way to the unlock page
let _refreshing = false;  // a status read in flight

// Ahead of every other listener (a capture listener at the window runs before the page's own): once the page is leaving
// for the lock, nothing may ask "Leave site?" (a form with unsaved edits, through Blazor's NavigationLock), which would
// keep the page on show behind the prompt with nobody there to answer it.
window.addEventListener('beforeunload', (event) => {
    if (_leaving) {
        event.stopImmediatePropagation();
    }
}, true);

/**
 * Leaves for the unlock page, which returns here once the session is unlocked. The page is hidden first, so nothing of it
 * stays on show while the unlock page loads, or if it cannot load (offline). Its unsaved work is lost (#655).
 */
export function leave() {
    if (_leaving) {
        return;
    }
    _leaving = true;
    stop();
    document.documentElement.style.visibility = 'hidden';
    const here = location.pathname + location.search + location.hash;
    location.assign(`${UnlockPath}?returnUrl=${encodeURIComponent(here)}`);
}

// One timer: to the lock time, where the server is asked before the page leaves (activity in another tab may have moved
// it); after a failed read, within a minute, never later than the lock time. Nothing polls while the user is idle.
function arm(afterFailure = false) {
    if (_timer !== null) {
        clearTimeout(_timer);
        _timer = null;
    }
    if (!_running) {
        return;
    }
    const untilLock = _lockAtMs === null ? Infinity : Math.max(_lockAtMs - serverNow(), 1_000);
    const wait = afterFailure ? Math.min(untilLock, ActivityIntervalMs) : untilLock;
    if (wait === Infinity) {
        return;
    }
    _timer = setTimeout(() => void refresh(), wait);
}

/** A read that failed: leave once the lock time has passed, otherwise ask again soon. */
function failed() {
    if (_lockAtMs !== null && serverNow() >= _lockAtMs) {
        leave();
    } else {
        arm(true);
    }
}

function apply(status) {
    _offsetMs = Date.parse(status.nowUtc) - Date.now();
    _lockAtMs = Date.parse(status.lockAtUtc);
    if (status.state === 'locked') {
        leave();
        return;
    }
    document.documentElement.style.visibility = '';
    arm();
}

/** Reads the session's status; a locked session leaves, a signed-out one reloads (the server sends it to sign in). */
async function refresh() {
    if (!_running || _refreshing) {
        return; // one read at a time: input past the lock time fires many events
    }
    _refreshing = true;
    try {
        let response;
        try {
            response = await fetch(`${AuthApi}/session`, { credentials: 'same-origin', headers: { Accept: 'application/json' } });
        } catch {
            failed(); // offline: keep the page until its own lock time, asking again meanwhile
            return;
        }
        await follow(response);
    } finally {
        _refreshing = false;
    }
}

/** What any answer of the API means for the page: session-locked leaves, unauthenticated reloads. */
async function follow(response) {
    if (response.ok) {
        if (response.status === 200) {
            apply(await response.json());
        }
        return true;
    }
    if (response.status === 401) {
        const problem = await response.json().catch(() => null);
        if (problem?.code === 'session-locked') {
            leave();
        } else {
            stop();
            location.reload();
        }
        return false;
    }
    failed();
    return false;
}

async function antiforgery(fresh) {
    if (_antiforgery === null || fresh) {
        const response = await fetch(`${AuthApi}/antiforgery`, { credentials: 'same-origin' });
        if (!response.ok) {
            throw new Error('antiforgery');
        }
        _antiforgery = await response.json();
    }
    return _antiforgery;
}

async function postActivity(fresh) {
    const token = await antiforgery(fresh);
    return fetch(`${AuthApi}/session/activity`, {
        method: 'POST',
        credentials: 'same-origin',
        headers: { [token.headerName]: token.requestToken },
    });
}

async function report() {
    _reporting = true;
    try {
        let response = await postActivity(false);
        if (response.status === 400) {
            // An antiforgery token from before a sign-in in another tab: once more with a new one.
            response = await postActivity(true);
        }
        if (await follow(response) && response.status === 204) {
            // Recorded: the lock moved. Ask for the new time rather than guess it.
            await refresh();
        }
    } catch {
        // Offline or refused: the next input tries again.
        _lastReportedAt = 0;
    } finally {
        _reporting = false;
    }
}

function onInput() {
    if (!_running || _reporting) {
        return;
    }
    // The lock time has passed: input cannot unlock, so the page leaves rather than report it.
    if (_lockAtMs !== null && serverNow() >= _lockAtMs) {
        void refresh();
        return;
    }
    const now = Date.now();
    if (now - _lastReportedAt < ActivityIntervalMs) {
        return;
    }
    _lastReportedAt = now;
    void report();
}

// Shown again (a tab brought back, a laptop woken): past the lock time it holds, the page is hidden at once, before the
// server is asked, and leaves only if the server says locked or cannot be reached; activity in another tab may have moved
// the lock, and then the page shows again with its work intact.
function onShown() {
    if (!_running || document.visibilityState === 'hidden') {
        return;
    }
    if (_lockAtMs !== null && serverNow() >= _lockAtMs) {
        document.documentElement.style.visibility = 'hidden';
    }
    void refresh();
}

function listen(target, eventName, handler, options) {
    target.addEventListener(eventName, handler, options);
    _listeners.push(() => target.removeEventListener(eventName, handler, options));
}

// Outside start and stop, so it outlives leave(): a page the browser restores from its back-forward cache (Back from the
// unlock page) starts over, and leaves again at once if its session is still locked.
let _started = false;
window.addEventListener('pageshow', (event) => {
    if (event.persisted && _started) {
        // Still hidden if it had left for the lock: it shows again only once the server says the session is active.
        _leaving = false;
        start();
    }
});

/** Starts the page's part of the lock. Safe to call again: it starts over. */
export function start() {
    _started = true;
    stop();
    _running = true;
    _lastReportedAt = 0;
    for (const eventName of ['keydown', 'pointerdown', 'pointermove', 'wheel', 'touchstart']) {
        listen(document, eventName, onInput, { capture: true, passive: true });
    }
    listen(document, 'visibilitychange', onShown, true);
    listen(window, 'pageshow', onShown, false);
    listen(window, 'focus', onShown, false);
    void refresh();
}

export function stop() {
    _running = false;
    for (const unregister of _listeners) {
        unregister();
    }
    _listeners = [];
    if (_timer !== null) {
        clearTimeout(_timer);
        _timer = null;
    }
}
