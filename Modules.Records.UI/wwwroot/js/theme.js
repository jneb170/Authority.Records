// Theme (roadmap 5.4): system, light or dark, stored under the same localStorage key as the React app ("ar.theme"),
// so one choice applies to both (they share an origin). Loaded in <head> so the page never flashes the wrong theme.
(function () {
    var key = 'ar.theme';
    var media = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;

    var memory = null; // the choice for this page when storage is blocked

    function read() {
        try {
            var v = window.localStorage.getItem(key);
            if (v === null && memory !== null) v = memory;
            return v === 'light' || v === 'dark' ? v : 'system';
        } catch (e) { return memory === 'light' || memory === 'dark' ? memory : 'system'; }
    }

    function apply() {
        var choice = read();
        var dark = choice === 'dark' || (choice === 'system' && media && media.matches);
        // Print layouts (a report on its way to paper) stay light in every theme.
        if (document.body && document.querySelector('.print-page-wrapper')) dark = false;
        var root = document.documentElement;
        root.setAttribute('data-theme', dark ? 'dark' : 'light');
        root.setAttribute('data-bs-theme', dark ? 'dark' : 'light'); // Bootstrap 5.3 components follow it
    }

    function sync() {
        var sel = document.getElementById('theme-selector');
        if (sel && sel.value !== read()) sel.value = read();
    }

    // Paper is always light: pages printed from the normal layout flip to light for the print dialog.
    window.addEventListener('beforeprint', function () {
        document.documentElement.setAttribute('data-theme', 'light');
        document.documentElement.setAttribute('data-bs-theme', 'light');
    });
    window.addEventListener('afterprint', apply);

    apply();
    if (media && media.addEventListener) media.addEventListener('change', function () { if (read() === 'system') apply(); });
    window.addEventListener('storage', function (e) { if (e.key === key) { apply(); sync(); } });

    // The selector in the page header is re-rendered by Blazor, so delegate from the document.
    document.addEventListener('change', function (e) {
        var t = e.target;
        if (!(t instanceof Element) || t.id !== 'theme-selector') return;
        memory = t.value;
        try { window.localStorage.setItem(key, t.value); } catch (err) { /* blocked: lasts for this page only */ }
        apply();
    });
    function refresh() { sync(); apply(); }
    new MutationObserver(refresh).observe(document.documentElement, { childList: true, subtree: true });
    document.addEventListener('DOMContentLoaded', refresh);
})();
