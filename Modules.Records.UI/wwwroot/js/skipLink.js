// "Skip to main content" (WCAG 2.4.1). Blazor's router intercepts in-page links and only scrolls,
// so move focus to <main> here. <main> is made focusable only while it holds that focus, so a
// mouse click inside it never draws a focus ring around the whole page. Delegated from the
// document so it keeps working however often Blazor re-renders the layout.
(function () {
    document.addEventListener('click', function (e) {
        var link = e.target instanceof Element ? e.target.closest('a.skip-link') : null;
        if (!link) return;
        var main = document.getElementById('main-content');
        if (!main) return;
        e.preventDefault();
        e.stopPropagation();
        main.setAttribute('tabindex', '-1');
        main.focus();
        main.addEventListener('blur', function () { main.removeAttribute('tabindex'); }, { once: true });
    }, true);
})();
