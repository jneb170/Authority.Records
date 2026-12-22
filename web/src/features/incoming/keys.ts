// The queue's single keys (the approved design): J and K move through the list, A accepts, E edits, R rejects, S skips.
// They work only while the focus is in the page (not the menu), never while typing or in a dialog or an open list, and can be turned
// off for the visit (WCAG 2.1.4: a dictation user's words must not answer a suggestion).
import { useSyncExternalStore } from 'react';

export type QueueKey = 'next' | 'previous' | 'accept' | 'edit' | 'reject' | 'skip';

const keys: Record<string, QueueKey> = {
  j: 'next',
  k: 'previous',
  a: 'accept',
  e: 'edit',
  r: 'reject',
  s: 'skip',
};

const nonTextInputs = new Set(['radio', 'checkbox', 'button', 'submit']);

/** Whether the focused control takes letters itself: a text box, or a list that jumps to what is typed. */
function takesLetters(target: EventTarget | null): boolean {
  if (!(target instanceof Element)) return false;
  if (target instanceof HTMLInputElement) return !nonTextInputs.has(target.type);
  return Boolean(
    target.closest(
      'textarea, select, [contenteditable="true"], [role="combobox"], [role="spinbutton"], [aria-haspopup="listbox"], [role="listbox"], [role="menu"], [role="dialog"], [role="alertdialog"]',
    ),
  );
}

export function queueKeyOf(
  event: Pick<
    KeyboardEvent,
    'key' | 'altKey' | 'ctrlKey' | 'metaKey' | 'shiftKey' | 'repeat' | 'defaultPrevented' | 'target'
  >,
): QueueKey | undefined {
  // Held down, a key would answer one suggestion after another.
  if (event.repeat || event.defaultPrevented || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey)
    return undefined;
  if (takesLetters(event.target)) return undefined;
  return keys[event.key.toLowerCase()];
}

// On until turned off, for as long as the app is open. Not stored: nothing of a user's work is kept in the browser.
let enabled = true;
const listeners = new Set<() => void>();
export function setKeysEnabled(on: boolean) {
  enabled = on;
  for (const listener of [...listeners]) listener();
}
export const useKeysEnabled = () =>
  useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    () => enabled,
  );
