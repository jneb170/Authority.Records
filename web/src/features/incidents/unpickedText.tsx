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

interface Pending {
  boxes: readonly SearchBox[];
  typed: string;
  proceed: () => void;
}

/**
 * `hold` answers whether the save must wait, having asked about it. Once the officer says to save without the text, the
 * same text is not asked about again, so a save that comes back with a question or a refusal is not warned twice.
 */
export function useUnpickedText(confirmLabel: string) {
  const [pending, setPending] = useState<Pending>();
  const accepted = useRef('');

  const hold = (boxes: readonly SearchBox[], proceed: () => void) => {
    const filled = boxes
      .map((box) => {
        const element = document.getElementById(box.id);
        return { box, text: element instanceof HTMLInputElement ? element.value.trim() : '' };
      })
      .filter((f) => f.text !== '');
    const typed = JSON.stringify(filled.map((f) => [f.box.id, f.text]));
    if (filled.length === 0 || typed === accepted.current) return false;
    setPending({ boxes: filled.map((f) => f.box), typed, proceed });
    return true;
  };

  const dialog = (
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
        accepted.current = pending.typed;
        setPending(undefined);
        pending.proceed();
      }}
    >
      Nothing was chosen from the list for what you typed in {pending?.boxes.map((b) => `“${b.label}”`).join(' and ')},
      so it will not be saved.
    </ConfirmDialog>
  );

  return { hold, dialog };
}
