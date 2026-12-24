// The menu of the pages the host serves (Shared/NavMenu.razor). It starts at the page's own entry, as the React app's does
// (web/src/layout/menuPlace.ts): each of these pages opened from there is a full page load. And a drawer left open in a window
// made wider is closed: the menu is then beside the page, not over it.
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

    place();
    new MutationObserver(place).observe(document.body, { childList: true, subtree: true, attributeFilter: ['aria-current'] });
    narrow.addEventListener('change', function () {
        var open = document.querySelector('.sidebar-open #menu-close');
        if (!narrow.matches && open) open.click();
    });
})();
