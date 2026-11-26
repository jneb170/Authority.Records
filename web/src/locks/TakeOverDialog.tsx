// "Take over the lock" (issue #127), as LockTakeoverButton.razor asks it on the classic pages: whose lock, what
// happens to their unsaved changes, and a required reason that goes in the audit trail with both names. Keyboard
// first: the reason field has focus, Enter sends, Escape cancels, focus stays in the dialog.
import { useRef, useState, type FormEvent } from 'react';
import { Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import { ApiProblem, ProblemCodes, type LockHolder } from '../api/problems';
import { Button } from '../components/Button';
import { ProblemMessage } from '../components/ProblemMessage';
import { TextField } from '../components/fields';
import styles from './TakeOverDialog.module.css';

/** LockTakeoverRules.ReasonMaxLength (Modules.Records.Domain/Common/Primitives/LockableAggregateRoot.cs). */
export const takeOverReasonMaxLength = 250;

/** The validator's message for a missing reason (LockTakeover.LockTakeoverReason), so both say the same. */
const reasonRequired = 'Give a reason for taking over the lock.';

export interface TakeOverDialogProps {
  /** Whose lock: the dialog is open while this is set. */
  holder: LockHolder | undefined;
  onCancel: () => void;
  /** Sends the take-over; resolves once this user holds the lock and the record is read again, throws the refusal. */
  onConfirm: (reason: string) => Promise<void>;
  /** The take-over is done: the screen is editing. */
  onDone: () => void;
  /** Refused in a way that ends the attempt (not allowed, freed or taken meanwhile): the banner shows why. */
  onRefused: () => void;
}

export function TakeOverDialog({ holder, onCancel, onConfirm, onDone, onRefused }: TakeOverDialogProps) {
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
      await onConfirm(trimmed);
      setBusy(false);
      onDone();
    } catch (e) {
      setBusy(false);
      if (e instanceof ApiProblem && e.code === ProblemCodes.validation) {
        setError(reasonError(e) ?? reasonRequired);
        field.current?.focus();
      } else if (e instanceof ApiProblem) {
        onRefused();
      } else {
        setFailure(e); // offline: keep the reason, so Take over can be pressed again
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
        {failure !== undefined && <ProblemMessage error={failure} action="Could not take over the lock" />}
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
