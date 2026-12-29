// Text typed in a search box with nothing chosen from its list is no part of a new report: said before the save, on
// the entry page and the blank report, so it is never left out unnoticed (roadmap 4.13).
import { useRef, useState } from 'react';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';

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
 * twice. `dialog` is given the save as it stands now, not as it stood when the question was asked: what arrived behind
 * the dialog (a possible duplicate report) is still seen.
 */
export function useUnpickedText<T = void>(confirmLabel: string) {
  const [pending, setPending] = useState<Pending<T>>();
  // By box, the text the officer has said to leave out.
  const accepted = useRef(new Map<string, string>());

  const hold = (boxes: readonly SearchBox[], context: T) => {
    const filled = boxes
      .map((box) => {
        const element = document.getElementById(box.id);
        return { box, text: element instanceof HTMLInputElement ? element.value.trim() : '' };
      })
      .filter((f) => f.text !== '' && f.text !== accepted.current.get(f.box.id));
    if (filled.length === 0) return false;
    const typed = new Map(filled.map((f) => [f.box.id, f.text]));
    setPending({ boxes: filled.map((f) => f.box), typed, context });
    return true;
  };

  const dialog = (proceed: (context: T) => void) => (
    <ConfirmDialog
      isOpen={pending !== undefined}
      title="Leave out what you typed?"
      cancelLabel="Go back"
      confirmLabel={confirmLabel}
      confirmVariant="primary"
      announceBody
      onCancel={() => {
        const first = pending?.boxes[0];
        setPending(undefined);
        if (first) focusAfterDialog(() => document.getElementById(first.id));
      }}
      onConfirm={() => {
        if (!pending) return;
        for (const [id, text] of pending.typed) {
          accepted.current.set(id, text);
          // Typing in the box again makes it a new question, even where it ends up holding the same words.
          document.getElementById(id)?.addEventListener('input', () => accepted.current.delete(id), { once: true });
        }
        setPending(undefined);
        proceed(pending.context);
      }}
    >
      Nothing was chosen from the list for what you typed in {pending?.boxes.map((b) => `“${b.label}”`).join(' and ')},
      so it will not be saved.
    </ConfirmDialog>
  );

  return { hold, dialog };
}
