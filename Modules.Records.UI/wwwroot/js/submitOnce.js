// Sends a form with a data-submit-once attribute once: a second click or Enter while the first is on its way does nothing.
// A sign-in code works once (roadmap 1.5 PR 5a), so sent twice, the page would show the refusal of the second although the
// first was accepted. A script file, not inline: the Content-Security-Policy allows only this site's.
(function () {
  'use strict';
  // How long an unanswered form stays sent: after it (the user pressed Stop, say) the form can be sent again.
  var UNANSWERED_MS = 10000;

  document.addEventListener('submit', function (event) {
    var form = event.target;
    if (!(form instanceof HTMLFormElement) || !form.hasAttribute('data-submit-once') || event.defaultPrevented) return;
    if (form.hasAttribute('data-submitted')) {
      event.preventDefault();
      return;
    }
    form.setAttribute('data-submitted', '');
    window.setTimeout(function () {
      form.removeAttribute('data-submitted');
    }, UNANSWERED_MS);
  });

  // Back to a page the browser kept: its form can be sent again.
  window.addEventListener('pageshow', function () {
    document.querySelectorAll('form[data-submitted]').forEach(function (form) {
      form.removeAttribute('data-submitted');
    });
  });
})();
