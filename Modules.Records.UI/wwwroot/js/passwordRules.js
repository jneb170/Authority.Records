// The set-password page's rules as the user types (roadmap 1.5, CJIS IA-5(1)(a)(4)): how many characters the new password
// has against the minimum that applies. Characters are counted as the server counts the maximum, by code point; the server
// decides, and gives each rule's reason when it refuses. A script file, not inline: the Content-Security-Policy allows
// only scripts from this site.
(function () {
  'use strict';
  var input = document.querySelector('input[data-password-rules]');
  var count = document.querySelector('[data-password-count]');
  if (!input || !count) return;
  var minimum = parseInt(input.getAttribute('data-password-rules'), 10) || 0;

  function update() {
    var length = Array.from(input.value).length;
    if (length === 0) {
      count.textContent = '';
    } else if (length < minimum) {
      count.textContent = length + ' of at least ' + minimum + ' characters.';
    } else {
      count.textContent = length + ' characters: long enough.';
    }
  }

  input.addEventListener('input', update);
  update();
})();
