// Theme (roadmap 5.4): system, light or dark, stored under the same localStorage key as the React app ("ar.theme"),
// so one choice applies to both (they share an origin). With nothing chosen on this device, the user's own default applies
// (roadmap 3.11, D26), from the copy the React app keeps under defaultKey. A choice made here stays on this device: the
// default is changed in the React app. Density ("ar.density") the same way, written as data-density for css/tokens.css;
// Automatic writes none (web/src/theme/preferences.ts). Loaded in <head> so the page never flashes the wrong theme.
(function () {
    var key = 'ar.theme';
    var defaultKey = 'ar.theme.default';
    var media = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;

    var memory = null; // the choice for this page when storage is blocked
    var densityKey = 'ar.density';
    var densities = ['auto', 'standard', 'comfortable', 'compact'];
    var densityMemory = null;

    function readDensity() {
        var stored = null, preset = null;
        try {
            stored = window.localStorage.getItem(densityKey);
            preset = window.localStorage.getItem(densityKey + '.default');
        } catch (e) { /* storage blocked */ }
        return [stored === null ? densityMemory : stored, preset].find(function (v) { return densities.indexOf(v) >= 0; }) || 'auto';
    }

    function read() {
        try {
            var v = window.localStorage.getItem(key);
            if (v === null && memory !== null) v = memory;
            if (v !== 'light' && v !== 'dark' && v !== 'system') v = window.localStorage.getItem(defaultKey);
            return v === 'light' || v === 'dark' ? v : 'system';
        } catch (e) { return memory === 'light' || memory === 'dark' ? memory : 'system'; }
    }

    function apply() {
        var choice = read();
        var dark = choice === 'dark' || (choice === 'system' && media && media.matches);
        var root = document.documentElement;
        root.setAttribute('data-direction', 'night'); // the direction the app ships with, as preferences.ts
        root.setAttribute('data-theme', dark ? 'dark' : 'light');
        root.setAttribute('data-bs-theme', dark ? 'dark' : 'light'); // Bootstrap 5.3 components follow it
        var density = readDensity();
        if (density === 'auto') root.removeAttribute('data-density');
        else root.setAttribute('data-density', density);
    }

    function sync() {
        var sel = document.getElementById('theme-selector');
        if (sel && sel.value !== read()) sel.value = read();
        var density = document.getElementById('density-selector');
        if (density && density.value !== readDensity()) density.value = readDensity();
    }

    // Paper is always light: pages printed from the normal layout flip to light for the print dialog.
    window.addEventListener('beforeprint', function () {
        document.documentElement.setAttribute('data-theme', 'light');
        document.documentElement.setAttribute('data-bs-theme', 'light');
    });
    window.addEventListener('afterprint', apply);

    apply();
    if (media && media.addEventListener) media.addEventListener('change', function () { if (read() === 'system') apply(); });
    window.addEventListener('storage', function (e) { if (e.key === null || [key, defaultKey, densityKey, densityKey + '.default'].indexOf(e.key) >= 0) { apply(); sync(); } });

    // The selectors in the menu are re-rendered by Blazor, so delegate from the document.
    document.addEventListener('change', function (e) {
        var t = e.target;
        if (!(t instanceof Element) || (t.id !== 'theme-selector' && t.id !== 'density-selector')) return;
        if (t.id === 'theme-selector') memory = t.value;
        else densityMemory = t.value;
        try { window.localStorage.setItem(t.id === 'theme-selector' ? key : densityKey, t.value); } catch (err) { /* blocked: lasts for this page only */ }
        apply();
    });
    function refresh() { sync(); apply(); }
    new MutationObserver(refresh).observe(document.documentElement, { childList: true, subtree: true });
    document.addEventListener('DOMContentLoaded', refresh);
})();
