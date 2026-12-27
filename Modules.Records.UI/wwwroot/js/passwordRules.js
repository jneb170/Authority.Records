// The set-password page's rules as the user types (roadmap 1.5, CJIS IA-5(1)(a)(4), (7)): how many characters the new
// password has against the minimum that applies and the most a password may have, which the field itself does not hold it to
// (a browser would cut a longer pasted one without a word). Counted as the server counts: the maximum in code points, the
// minimum in those that show, so an invisible format character (a zero-width space) counts for nothing. The server decides,
// and gives each rule's reason when it refuses. The count is shown as the user types; a screen reader hears only when the
// password becomes too short, long enough or too long, not every keystroke. A script file, not inline: the
// Content-Security-Policy allows only this site's.
(function () {
  'use strict';
  var input = document.querySelector('input[data-password-rules]');
  var count = document.querySelector('[data-password-count]');
  var status = document.querySelector('[data-password-status]');
  if (!input || !count) return;
  var minimum = parseInt(input.getAttribute('data-password-rules'), 10) || 0;
  var maximum = parseInt(input.getAttribute('data-password-maximum'), 10) || Infinity;
  var format = /\p{Cf}/u;
  var was = null;

  function visibleLength(value) {
    var length = 0;
    Array.from(value).forEach(function (c) {
      if (!format.test(c)) length++;
    });
    return length;
  }

  function update() {
    var length = visibleLength(input.value);
    var total = Array.from(input.value).length;
    var is = total > maximum ? 'long' : length >= minimum ? 'enough' : 'short';
    if (length === 0 && is !== 'long') {
      count.textContent = '';
      return;
    }
    if (is === 'long') {
      count.textContent = total + ' characters: too long. Use at most ' + maximum + '.';
    } else if (is === 'short') {
      count.textContent = length + ' of at least ' + minimum + ' characters.';
    } else {
      count.textContent = length + ' characters: long enough.';
    }
    if (status && is !== was) {
      status.textContent = is === 'long'
        ? 'The new password is too long. Use at most ' + maximum + ' characters.'
        : is === 'enough'
          ? 'The new password is long enough.'
          : 'The new password needs at least ' + minimum + ' characters.';
    }
    was = is;
  }

  input.addEventListener('input', update);
  update();
})();
