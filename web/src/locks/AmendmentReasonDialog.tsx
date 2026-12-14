// Changing an approved report (roadmap 1.1 PR 3; an arrest report too, #501): Modify asks why before it takes the lock,
// and the reason opens an amendment that records who, when and why, shown on the report and in the audit trail. Asked as
// TakeOverDialog asks its reason: the field has the focus, Enter sends, Escape cancels, a missing or refused reason is
// said on the field and focuses it, and focus stays in the dialog while it sends.
import { useRef, useState, type FormEvent } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../layout/actionSlot';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { Button } from '../components/Button';
import { TextField } from '../components/fields';
import { ProblemMessage } from '../components/ProblemMessage';
import styles from './TakeOverDialog.module.css';
import { useReportUnsaved } from '../components/useUnsavedGuard';

/** ReportReviewRules.MaxAmendmentReasonLength (Modules.Records.Domain/Common/ReportApproval.cs). */
export const amendmentReasonMaxLength = 500;

/** The validators' message for a missing reason (StartIncidentAmendmentValidator, StartArrestAmendmentValidator). */
const reasonRequired = 'Say why you are changing this approved report.';

export interface AmendmentReasonDialogProps {
  isOpen: boolean;
  onCancel: () => void;
  /**
   * Starts the amendment with the reason and takes the lock. Resolves once that is settled either way (a refusal of
   * the lock is the banner's to show); throws a 400 `validation`, which belongs to the reason field, or a failure to
   * get an answer (offline, 429, 5xx), which the dialog shows, staying open with the reason to send it again.
   */
  onConfirm: (reason: string) => Promise<void>;
}

export function AmendmentReasonDialog({ isOpen, onCancel, onConfirm }: AmendmentReasonDialogProps) {
  // The reason counts as unsaved input while the dialog is open (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(isOpen);
  const [busy, setBusy] = useState(false);
  return (
    <ModalOverlay
      isOpen={isOpen}
      onOpenChange={(open) => !open && !busy && onCancel()}
      isDismissable={!busy}
      isKeyboardDismissDisabled={busy}
      className={styles.overlay}
    >
      <Modal className={styles.modal}>
        <Dialog className={styles.dialog}>
          {isOpen && <AmendmentForm busy={busy} setBusy={setBusy} onCancel={onCancel} onConfirm={onConfirm} />}
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

function AmendmentForm({
  busy,
  setBusy,
  onCancel,
  onConfirm,
}: Omit<AmendmentReasonDialogProps, 'isOpen'> & { busy: boolean; setBusy: (busy: boolean) => void }) {
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const [failure, setFailure] = useState<unknown>();
  const field = useRef<HTMLInputElement & HTMLTextAreaElement>(null);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    // Rendered in a portal: a submit must not reach the editor's own form.
    event.stopPropagation();
    if (busy) return;
    const trimmed = reason.trim();
    const invalid = !trimmed
      ? reasonRequired
      : trimmed.length > amendmentReasonMaxLength
        ? `The reason can't be longer than ${amendmentReasonMaxLength} characters.`
        : undefined;
    if (invalid) {
      setError(invalid);
      field.current?.focus();
      return;
    }
    setBusy(true);
    setError(undefined);
    setFailure(undefined);
    try {
      await onConfirm(trimmed);
    } catch (e) {
      if (e instanceof ApiProblem && e.code === ProblemCodes.validation) {
        setError(reasonError(e) ?? reasonRequired);
        field.current?.focus();
      } else {
        setFailure(e); // offline, rate limited, the server failing: keep the reason, so it can be sent again
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <form onSubmit={(e) => void submit(e)} noValidate>
      <Heading slot="title" className={styles.title}>
        Change an approved report?
      </Heading>
      <div className={styles.body}>
        <p>
          This report is approved. Your reason is recorded on the report with your name, and every change you save is in
          the audit trail.
        </p>
        <TextField
          label="Why are you changing it?"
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
          maxLength={amendmentReasonMaxLength}
          autoComplete="off"
          error={error}
          description={`Up to ${amendmentReasonMaxLength} characters.`}
        />
        {failure !== undefined && <ProblemMessage error={failure} action="Could not start changing the report" />}
      </div>
      <div className={styles.actions}>
        <Button onPress={onCancel} isDisabled={busy}>
          Cancel
        </Button>
        <Button variant="primary" type="submit" isDisabled={busy}>
          {busy ? 'Starting…' : 'Change the report'}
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
