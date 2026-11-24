// Asks for confirmation before a form with a data-confirm attribute submits. Replaces inline
// onsubmit="return confirm(...)" handlers, which the Content-Security-Policy blocks (issue #133).
document.addEventListener("submit", (event) => {
    const form = event.target;
    if (!(form instanceof HTMLFormElement)) return;
    const message = form.dataset.confirm;
    if (message && !window.confirm(message)) event.preventDefault();
});
