// "Take over the lock" (issue #127), as LockTakeoverButton.razor asks it on the classic pages: whose lock, what
// happens to their unsaved changes, and a required reason that goes in the audit trail with both names. Keyboard
// first: the reason field has focus, Enter sends, Escape cancels, focus stays in the dialog.
import { useRef, useState, type FormEvent } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../layout/actionSlot';
import { ApiProblem, ProblemCodes, type LockHolder } from '../api/problems';
import { Button } from '../components/Button';
import { ProblemMessage } from '../components/ProblemMessage';
import { StatusMessage } from '../components/StatusMessage';
import { TextField } from '../components/fields';
import { isTransient } from './useRecordLock';
import styles from './TakeOverDialog.module.css';
import { useReportUnsaved } from '../components/useUnsavedGuard';

/** LockTakeoverRules.ReasonMaxLength (Modules.Records.Domain/Common/Primitives/LockableAggregateRoot.cs). */
export const takeOverReasonMaxLength = 250;

/**
 * The record was not read again after a take-over, so the lock was let go: the take-over itself went through (the
 * previous holder lost the lock, and the audit trail says so), but nobody holds the record now.
 */
export class NewestReadNotSeen extends Error {
  constructor() {
    super(
      'You took over the lock, but the newest version of the record could not be read, so the lock was let go again and ' +
        'nobody holds it now. Try again, or reload the page.',
    );
    this.name = 'NewestReadNotSeen';
  }
}

/** The validator's message for a missing reason (LockTakeover.LockTakeoverReason), so both say the same. */
const reasonRequired = 'Give a reason for taking over the lock.';

export interface TakeOverDialogProps {
  /** Whose lock: the dialog is open while this is set. */
  holder: LockHolder | undefined;
  onCancel: () => void;
  /**
   * Sends the take-over of `holder`'s lock; resolves once this user holds the lock and the record is read again
   * (`'acquired'` when it had been released meanwhile), throws the refusal.
   */
  onConfirm: (reason: string, holderId: string) => Promise<'taken-over' | 'acquired'>;
  /** The take-over is done: the screen is editing. */
  onDone: (outcome: 'taken-over' | 'acquired') => void;
  /** Refused in a way that ends the attempt (not allowed, freed or taken meanwhile): the banner shows why. */
  onRefused: () => void;
}

export function TakeOverDialog({ holder, onCancel, onConfirm, onDone, onRefused }: TakeOverDialogProps) {
  // The reason counts as unsaved input while the dialog is open (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(holder !== undefined);
  const [busy, setBusy] = useState(false);
  return (
    <ModalOverlay
      isOpen={holder !== undefined}
      onOpenChange={(open) => !open && !busy && onCancel()}
      isDismissable={!busy}
      isKeyboardDismissDisabled={busy}
      className={styles.overlay}
    >
      <Modal className={styles.modal}>
        <Dialog className={styles.dialog}>
          {holder && (
            <TakeOverForm
              holder={holder}
              busy={busy}
              setBusy={setBusy}
              onCancel={onCancel}
              onConfirm={onConfirm}
              onDone={onDone}
              onRefused={onRefused}
            />
          )}
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

function TakeOverForm({
  holder,
  busy,
  setBusy,
  onCancel,
  onConfirm,
  onDone,
  onRefused,
}: Required<Omit<TakeOverDialogProps, 'holder'>> & {
  holder: LockHolder;
  busy: boolean;
  setBusy: (busy: boolean) => void;
}) {
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const [failure, setFailure] = useState<unknown>();
  const field = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const name = holder.displayName || undefined;

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (busy) return;
    const trimmed = reason.trim();
    if (!trimmed) {
      setError(reasonRequired);
      field.current?.focus();
      return;
    }
    setBusy(true);
    setError(undefined);
    setFailure(undefined);
    try {
      const outcome = await onConfirm(trimmed, holder.userId);
      setBusy(false);
      onDone(outcome);
    } catch (e) {
      setBusy(false);
      if (e instanceof ApiProblem && e.code === ProblemCodes.validation) {
        setError(reasonError(e) ?? reasonRequired);
        field.current?.focus();
      } else if (e instanceof ApiProblem && !isTransient(e)) {
        onRefused(); // not allowed, freed or changed hands meanwhile: the banner says which
      } else {
        setFailure(e); // offline, rate limited, the server failing: keep the reason, so it can be sent again
      }
    }
  };

  return (
    <form onSubmit={(e) => void submit(e)} noValidate>
      <Heading slot="title" className={styles.title}>
        Take over {name ? `${name}’s` : 'another user’s'} lock?
      </Heading>
      <div className={styles.body}>
        <p>
          {name ?? 'Another user'} is editing this record. If you take over, the changes they have not saved cannot be
          saved, and the next time they save they are told that you took the lock, when and why.
        </p>
        <TextField
          label="Reason"
          isRequired
          // The dialog opens to ask for the reason: focus starts there (WAI-ARIA APG dialog pattern).
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          inputRef={field}
          value={reason}
          onChange={(value) => {
            setReason(value);
            if (error) setError(undefined);
          }}
          maxLength={takeOverReasonMaxLength}
          autoComplete="off"
          error={error}
          description={`It goes in the audit trail with your name and theirs. Up to ${takeOverReasonMaxLength} characters.`}
        />
        {failure instanceof NewestReadNotSeen ? (
          <StatusMessage kind="error" title="Could not edit after the take-over">
            {failure.message}
          </StatusMessage>
        ) : (
          failure !== undefined && <ProblemMessage error={failure} action="Could not take over the lock" />
        )}
      </div>
      <div className={styles.actions}>
        <Button onPress={onCancel} isDisabled={busy}>
          Cancel
        </Button>
        <Button variant="danger" type="submit" isDisabled={busy}>
          {busy ? 'Taking over…' : 'Take over and edit'}
        </Button>
      </div>
    </form>
  );
}

/** The validator's message for the reason (`Reason`), if that is what it refused. */
function reasonError(problem: ApiProblem): string | undefined {
  const errors = problem.problem.errors ?? {};
  const key = Object.keys(errors).find((k) => k.toLowerCase() === 'reason');
  return key ? errors[key]?.[0] : undefined;
}
