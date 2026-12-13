// The set-password page's rules as the user types (roadmap 1.5, CJIS IA-5(1)(a)(4)): how many characters the new password
// has against the minimum that applies. Counted as the server counts the minimum: code points that show, so an invisible
// format character (a zero-width space) counts for nothing. The server decides, and gives each rule's reason when it
// refuses. The count is shown as the user types; a screen reader hears only when the password reaches the minimum or falls
// below it again, not every keystroke. A script file, not inline: the Content-Security-Policy allows only this site's.
(function () {
  'use strict';
  var input = document.querySelector('input[data-password-rules]');
  var count = document.querySelector('[data-password-count]');
  var status = document.querySelector('[data-password-status]');
  if (!input || !count) return;
  var minimum = parseInt(input.getAttribute('data-password-rules'), 10) || 0;
  var format = /\p{Cf}/u;
  var wasLongEnough = null;

  function visibleLength(value) {
    var length = 0;
    Array.from(value).forEach(function (c) {
      if (!format.test(c)) length++;
    });
    return length;
  }

  function update() {
    var length = visibleLength(input.value);
    var longEnough = length >= minimum;
    if (length === 0) {
      count.textContent = '';
    } else if (!longEnough) {
      count.textContent = length + ' of at least ' + minimum + ' characters.';
    } else {
      count.textContent = length + ' characters: long enough.';
    }
    if (status && length > 0 && longEnough !== wasLongEnough) {
      status.textContent = longEnough
        ? 'The new password is long enough.'
        : 'The new password needs at least ' + minimum + ' characters.';
    }
    wasLongEnough = length > 0 ? longEnough : wasLongEnough;
  }

  input.addEventListener('input', update);
  update();
})();
