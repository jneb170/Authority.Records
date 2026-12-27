// The menu of the pages the host serves (Shared/NavMenu.razor). It starts at the page's own entry, as the React app's does
// (web/src/layout/menuPlace.ts): each of these pages opened from there is a full page load. And a drawer left open in a window
// made wider is closed: the menu is then beside the page, not over it. And its groups fold, as the person left them here or in
// the React app, which keeps the same value (web/src/layout/menuFolds.ts).
(function () {
    var narrow = window.matchMedia('(max-width: 52rem)'); // frame.css's drawer
    var placed = null;

    // Blazor draws the menu twice (from the server, then in the circuit), and its entries after it: once for each, when the
    // page's entry is there. Moving between these pages keeps the menu, and where the user has it.
    function place() {
        var menu = document.getElementById('app-sidebar');
        if (!menu || menu === placed || narrow.matches) return;
        var entry = menu.querySelector('[aria-current="page"]');
        if (!entry) return;
        placed = menu;
        var view = menu.getBoundingClientRect();
        var at = entry.getBoundingClientRect();
        if (at.top < view.top || at.bottom > view.bottom)
            menu.scrollTop += at.top - view.top - (view.height - at.height) / 2;
    }

    var unstored = {}; // the choices for this page when storage is blocked

    function choices(user) {
        try {
            var value = JSON.parse(unstored[user] || window.localStorage.getItem('ar.menu.' + user));
            return value && typeof value === 'object' && !Array.isArray(value) ? value : {};
        } catch (e) { return {}; }
    }

    function fold() {
        var nav = document.querySelector('#app-sidebar nav[data-user]');
        if (!nav) return;
        var chosen = choices(nav.dataset.user);
        nav.querySelectorAll('.menu-fold').forEach(function (button) {
            var open = Object.prototype.hasOwnProperty.call(chosen, button.dataset.group) ? chosen[button.dataset.group] : null;
            if (typeof open === 'boolean' && button.getAttribute('aria-expanded') !== String(open))
                button.setAttribute('aria-expanded', String(open));
        });
    }

    document.addEventListener('click', function (e) {
        var button = e.target instanceof Element ? e.target.closest('#app-sidebar .menu-fold') : null;
        var nav = button && button.closest('nav[data-user]');
        if (!nav) return;
        var user = nav.dataset.user;
        var chosen = choices(user);
        chosen[button.dataset.group] = button.getAttribute('aria-expanded') !== 'true';
        var text = JSON.stringify(chosen);
        try {
            window.localStorage.setItem('ar.menu.' + user, text);
            delete unstored[user];
        } catch (err) { unstored[user] = text; }
        fold();
    });
    window.addEventListener('storage', fold);

    // Folded first, so the page's entry is looked for where it then is.
    function update() { fold(); place(); }
    update();
    new MutationObserver(update).observe(document.body, { childList: true, subtree: true, attributeFilter: ['aria-current', 'aria-expanded'] });
    narrow.addEventListener('change', function () {
        var open = document.querySelector('.sidebar-open #menu-close');
        if (!narrow.matches && open) open.click();
    });
})();
