/**
 * Moves the focus once a closing dialog has given it back. React Aria returns the focus to the dialog's trigger when
 * the dialog unmounts, a frame later, so focusing at once would be undone: wait two frames, then focus.
 */
export function focusAfterDialog(target: () => HTMLElement | null | undefined) {
  requestAnimationFrame(() => requestAnimationFrame(() => target()?.focus()));
}
