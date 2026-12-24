// The menu of the pages the host serves (Shared/NavMenu.razor). It stays where the last page left it, whether that was one of
// these or a screen of the React app, which keeps the same key (web/src/layout/menuScroll.ts). And a drawer left open in a
// window made wider is closed: the menu is then beside the page, not over it.
(function () {
    var key = 'ar.menuScroll';
    var narrow = window.matchMedia('(max-width: 52rem)'); // frame.css's drawer
    var at = 0;
    try { at = Number(window.sessionStorage.getItem(key)) || 0; } catch (e) { /* storage blocked: from the top */ }
    var menu = null;
    var placing = false;

    // Blazor draws the menu twice (from the server, then in the circuit), and its entries after it: put back each time, until
    // the menu is long enough to reach the place or the user moves it.
    function place() {
        var el = document.getElementById('app-sidebar');
        if (!el || narrow.matches) return;
        if (el !== menu) {
            menu = el;
            placing = true;
            ['wheel', 'touchmove', 'keydown', 'pointerdown'].forEach(function (moved) {
                el.addEventListener(moved, function () { placing = false; }, { passive: true });
            });
            el.addEventListener('scroll', function () { if (!placing) at = el.scrollTop; }, { passive: true });
        }
        if (!placing) return;
        el.scrollTop = at;
        if (Math.abs(el.scrollTop - at) < 2 && el.scrollHeight > el.clientHeight) placing = false;
    }

    place();
    new MutationObserver(place).observe(document.body, { childList: true, subtree: true });
    window.addEventListener('pagehide', function () {
        if (narrow.matches) return;
        try { window.sessionStorage.setItem(key, String(Math.round(at))); } catch (e) { /* not kept */ }
    });
    narrow.addEventListener('change', function () {
        var open = document.querySelector('.sidebar-open #menu-close');
        if (!narrow.matches && open) open.click();
    });
})();
