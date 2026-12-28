/**
 * Moves the focus to an element that a state change has just rendered. A one-frame `requestAnimationFrame` can fire
 * before React has committed that change (a slow device, a busy main thread), find nothing and drop the focus for
 * good; this asks again each frame until the element exists, for about a second, then gives up. `target` is read
 * afresh on every frame.
 */
export function focusWhenPresent(target: () => HTMLElement | null | undefined, frames = 60) {
  const attempt = (left: number) =>
    requestAnimationFrame(() => {
      const element = target();
      if (element) element.focus();
      else if (left > 1) attempt(left - 1);
    });
  attempt(frames);
}

/**
 * Does something once a closing dialog or menu has given the focus back. React Aria returns the focus to its trigger
 * when it unmounts, a frame later, so moving the focus at once would be undone: wait two frames.
 */
export function afterDialog(run: () => void) {
  requestAnimationFrame(() => requestAnimationFrame(run));
}

/**
 * Moves the focus once a closing dialog has given it back (`afterDialog`), asking again for about a second if the
 * target is not rendered yet (`focusWhenPresent`).
 */
export function focusAfterDialog(target: () => HTMLElement | null | undefined) {
  afterDialog(() => focusWhenPresent(target));
}

/**
 * Focuses `target` once a dialog has closed, if the dialog had nothing to give the focus back to: what opened it has
 * left the page.
 */
export function focusIfDialogLostIt(target: () => HTMLElement | null | undefined) {
  afterDialog(() => {
    if (document.activeElement === null || document.activeElement === document.body) focusWhenPresent(target);
  });
}

/**
 * Moves the focus to `target` if the focused control goes (what it asked for has replaced it), and leaves it where the
 * person has it otherwise. Watches for about a second.
 */
export function focusIfLost(target: () => HTMLElement | null | undefined, frames = 60) {
  const look = (left: number) =>
    requestAnimationFrame(() => {
      if (document.activeElement === null || document.activeElement === document.body) focusWhenPresent(target);
      else if (left > 1) look(left - 1);
    });
  look(frames);
}

/**
 * Moves the focus to `target` once the control that had it has gone from the page, or the dialog that control opened has
 * closed. Where the person has put the focus on something else, it stays there, and is no longer watched: a menu they
 * open and close a moment later loses the focus for a frame too.
 */
export function focusIfLostByNow(target: () => HTMLElement | null | undefined, frames = 60) {
  const look = (left: number) =>
    requestAnimationFrame(() => {
      const active = document.activeElement;
      if (active === null || active === document.body) focusWhenPresent(target);
      else if (left > 1 && active.closest('[role="dialog"], [role="alertdialog"]')) look(left - 1);
    });
  afterDialog(() => look(frames));
}

/** Whether somebody is typing or choosing: the focus is in a field, an open list or a dialog, and must not be taken from it. */
export const isTyping = () =>
  Boolean(
    document.activeElement?.closest(
      'input, textarea, select, [contenteditable="true"], [role="listbox"], [role="dialog"], [role="alertdialog"]',
    ),
  );

/** The first field inside `element` that takes input; a list to choose from is its button, not the hidden select in it. */
export function firstEditableIn(element: Element): HTMLElement | null {
  const fields = element.querySelectorAll<HTMLElement>(
    'input:not([type="hidden"]):not([readonly]):not([disabled]), textarea:not([readonly]):not([disabled]), select:not([disabled]), button[aria-haspopup="listbox"]:not([disabled])',
  );
  return [...fields].find((field) => !field.closest('[aria-hidden="true"]')) ?? null;
}

/** The first field of the form `formId` that takes input, to focus when editing starts from a dialog. */
export function firstEditableField(formId: string): HTMLElement | null {
  const form = document.getElementById(formId);
  return form && firstEditableIn(form);
}

/** The first button of the bar that says the record is being edited: where the focus goes when Modify, which had it, is gone. */
export const editingBarButton = () => document.querySelector<HTMLElement>('[data-editing-bar] button');
