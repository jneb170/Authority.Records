// Text typed in a search box with nothing chosen from its list is no part of what is saved: said before the save, so it
// is never left out unnoticed (roadmap 4.13).
import { useRef, useState } from 'react';
import { ConfirmDialog } from './ConfirmDialog';
import { focusAfterDialog } from './focusAfterDialog';

export interface SearchBox {
  /** The input's id. A box that is not on the page holds nothing. */
  id: string;
  label: string;
}

interface Pending<T> {
  boxes: readonly SearchBox[];
  typed: ReadonlyMap<string, string>;
  context: T;
}

/**
 * `hold` answers whether the save must wait, having asked about it. Once the officer says to save without the text, it
 * is not asked about again until a box is typed in, so a save that comes back with a question or a refusal is not warned
 * twice. The screen draws `UnpickedTextDialog`, which goes on with the save.
 */
export function useUnpickedText<T = void>() {
  const [pending, setPending] = useState<Pending<T>>();
  // By box, the text the officer has said to leave out. A box that left the page and came back (the next edit of a
  // record) is a new one, and asks again.
  const accepted = useRef(new WeakMap<Element, string>());

  const hold = (boxes: readonly SearchBox[], context: T) => {
    const filled = boxes
      .map((box) => {
        const element = document.getElementById(box.id);
        return { box, element, text: element instanceof HTMLInputElement ? element.value.trim() : '' };
      })
      .filter((f) => f.text !== '' && f.element !== null && f.text !== accepted.current.get(f.element));
    if (filled.length === 0) return false;
    const typed = new Map(filled.map((f) => [f.box.id, f.text]));
    setPending({ boxes: filled.map((f) => f.box), typed, context });
    return true;
  };

  const goBack = () => {
    const first = pending?.boxes[0];
    setPending(undefined);
    if (first) focusAfterDialog(() => document.getElementById(first.id));
  };

  /** Takes what was asked about as left out; answers with the save it held. */
  const leaveOut = () => {
    if (!pending) return undefined;
    for (const [id, text] of pending.typed) {
      const element = document.getElementById(id);
      if (!element) continue;
      accepted.current.set(element, text);
      // Typing in the box again makes it a new question, even where it ends up holding the same words.
      element.addEventListener('input', () => accepted.current.delete(element), { once: true });
    }
    setPending(undefined);
    return pending;
  };

  return { hold, pending, goBack, leaveOut };
}

export interface UnpickedTextDialogProps<T> {
  unpicked: ReturnType<typeof useUnpickedText<T>>;
  confirmLabel: string;
  /**
   * The save as it stands now, not as it stood when the question was asked: what arrived behind the dialog (a possible
   * duplicate report) is still seen.
   */
  onProceed: (context: T) => void;
}

/** The question itself, drawn once on a screen that holds its save with `useUnpickedText`. */
export function UnpickedTextDialog<T>({ unpicked, confirmLabel, onProceed }: UnpickedTextDialogProps<T>) {
  return (
    <ConfirmDialog
      isOpen={unpicked.pending !== undefined}
      title="Leave out what you typed?"
      cancelLabel="Go back"
      confirmLabel={confirmLabel}
      confirmVariant="primary"
      announceBody
      onCancel={unpicked.goBack}
      onConfirm={() => {
        const held = unpicked.leaveOut();
        if (held) onProceed(held.context);
      }}
    >
      Nothing was chosen from the list for what you typed in{' '}
      {unpicked.pending?.boxes.map((b) => `“${b.label}”`).join(' and ')}, so it will not be saved.
    </ConfirmDialog>
  );
}
