// Amending an approved report (roadmap 1.1 PR 3): Modify on an approved report asks why before it takes the lock, and
// the reason opens the amendment (POST /incidents/{id}/amendments), recorded on the report and in the audit trail. As
// TakeOverDialog asks its reason: the field has the focus, a missing reason is said on the field and focuses it.
import { useRef, useState, type FormEvent } from 'react';
import { Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import { Button } from '../../../components/Button';
import { TextField } from '../../../components/fields';
import dialogStyles from '../../../components/ConfirmDialog.module.css';

/** The domain's limit on the reason (ReportReviewRules.MaxAmendmentReasonLength). */
export const amendmentReasonMax = 500;

const reasonRequired = 'Say why you are changing this approved report.';

export interface AmendmentDialogProps {
  isOpen: boolean;
  /** The agency sends an amended report back for approval (ReportAmendmentMode RequiresReapproval). */
  requiresReapproval: boolean;
  busy: boolean;
  onCancel: () => void;
  onConfirm: (reason: string) => void;
}

export function AmendmentDialog({ isOpen, requiresReapproval, busy, onCancel, onConfirm }: AmendmentDialogProps) {
  return (
    <ModalOverlay
      isOpen={isOpen}
      onOpenChange={(open) => !open && !busy && onCancel()}
      isDismissable={!busy}
      isKeyboardDismissDisabled={busy}
      className={dialogStyles.overlay}
    >
      <Modal className={dialogStyles.modal}>
        <Dialog className={dialogStyles.dialog}>
          {isOpen && (
            <AmendmentForm
              requiresReapproval={requiresReapproval}
              busy={busy}
              onCancel={onCancel}
              onConfirm={onConfirm}
            />
          )}
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

function AmendmentForm({ requiresReapproval, busy, onCancel, onConfirm }: Omit<AmendmentDialogProps, 'isOpen'>) {
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const field = useRef<HTMLInputElement & HTMLTextAreaElement>(null);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    event.stopPropagation();
    if (busy) return;
    const trimmed = reason.trim();
    const invalid = !trimmed
      ? reasonRequired
      : trimmed.length > amendmentReasonMax
        ? `Must be ${amendmentReasonMax} characters or fewer.`
        : undefined;
    if (invalid) {
      setError(invalid);
      field.current?.focus();
      return;
    }
    onConfirm(trimmed);
  };

  return (
    <form onSubmit={submit} noValidate aria-label="Change an approved report">
      <Heading slot="title" className={dialogStyles.title}>
        Change an approved report?
      </Heading>
      <p className={dialogStyles.body}>
        This report is approved. Your reason is recorded on the report with your name, and every change you save is in
        the audit trail.
        {requiresReapproval ? ' Your agency sends a changed report back for approval before it can close.' : ''}
      </p>
      <TextField
        id="amendment-reason"
        label="Why are you changing it?"
        isRequired
        multiline
        rows={3}
        // The dialog opens to ask for the reason: focus starts there (WAI-ARIA APG dialog pattern).
        // eslint-disable-next-line jsx-a11y/no-autofocus
        autoFocus
        inputRef={field}
        value={reason}
        onChange={(v) => {
          setReason(v);
          if (error) setError(undefined);
        }}
        error={error}
        maxLength={amendmentReasonMax}
        description={`Up to ${amendmentReasonMax} characters.`}
      />
      <div className={dialogStyles.actions}>
        <Button onPress={onCancel} isDisabled={busy}>
          Cancel
        </Button>
        <Button type="submit" variant="primary" isDisabled={busy}>
          {busy ? 'Starting…' : 'Change the report'}
        </Button>
      </div>
    </form>
  );
}
