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
 * Moves the focus once a closing dialog has given it back. React Aria returns the focus to the dialog's trigger when
 * the dialog unmounts, a frame later, so focusing at once would be undone: wait two frames, then focus (`focusWhenPresent`: it asks again for about
 * a second if the target is not rendered yet).
 */
export function focusAfterDialog(target: () => HTMLElement | null | undefined) {
  requestAnimationFrame(() => requestAnimationFrame(() => focusWhenPresent(target)));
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

/** The first field of the form `formId` that takes input, to focus when editing starts from a dialog. */
export function firstEditableField(formId: string): HTMLElement | null {
  return (
    document
      .getElementById(formId)
      ?.querySelector<HTMLElement>(
        'input:not([type="hidden"]):not([readonly]):not([disabled]), textarea:not([readonly]):not([disabled]), select:not([disabled])',
      ) ?? null
  );
}
