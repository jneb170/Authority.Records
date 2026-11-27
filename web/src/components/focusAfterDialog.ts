/**
 * Moves the focus once a closing dialog has given it back. React Aria returns the focus to the dialog's trigger when
 * the dialog unmounts, a frame later, so focusing at once would be undone: wait two frames, then focus.
 */
export function focusAfterDialog(target: () => HTMLElement | null | undefined) {
  requestAnimationFrame(() => requestAnimationFrame(() => target()?.focus()));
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
