// Correct incident number (the owner's rulings of 14 December 2026, Documents/rulings/web-incidents.md). The number is
// read only once the report exists; someone granted incident.correct-number fixes a wrong one here (a number the state
// rejects), with a reason. The server decides: the number's rules, a number another report already has, the report's
// state and lock. A refusal about a field is said on that field and focuses it; any other stays in the dialog with what
// was typed, so it can be sent again. Asked as AmendmentReasonDialog asks: the first field has the focus, Enter sends,
// Escape cancels, and focus stays in the dialog while it sends.
import { useRef, useState, type FormEvent } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../../layout/actionSlot';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import styles from '../../locks/TakeOverDialog.module.css';

/** IncidentNumberCorrectionRules (Modules.Records.Domain/Common/IncidentNumberCorrectionRules.cs). */
export const correctedNumberMaxLength = 12;
export const numberCorrectionReasonMaxLength = 500;

const reasonRequired = 'Say why the incident number is being corrected.';

/** The number as the server stores it: trimmed, in capitals. */
export const normalizeIncidentNumber = (value: string) => value.trim().toUpperCase();

/** The server's rules for the corrected number (IncidentNumberCorrectionRules.Problem), in its words. */
export function incidentNumberProblem(value: string): string | undefined {
  const number = normalizeIncidentNumber(value);
  if (!number) return 'Enter the corrected incident number.';
  if (/\s/.test(number)) return "The incident number can't have a blank in it (NIBRS error 115).";
  if (/[^A-Z0-9-]/.test(number))
    return 'The incident number can use only the letters A to Z, the digits 0 to 9 and hyphens (NIBRS error 117).';
  if (number.length > correctedNumberMaxLength)
    return `The incident number can't be longer than ${correctedNumberMaxLength} characters, the most NIBRS can report.`;
  return undefined;
}

export interface CorrectNumberDialogProps {
  isOpen: boolean;
  /** The number the report has now. */
  current: string;
  onCancel: () => void;
  /** Sends the correction; resolves once it is saved, throws the server's refusal or a failure to get an answer. */
  onConfirm: (incidentNumber: string, reason: string) => Promise<void>;
}

export function CorrectNumberDialog({ isOpen, current, onCancel, onConfirm }: CorrectNumberDialogProps) {
  // What is typed counts as unsaved input while the dialog is open (classic B0, D17), with no prompt on leaving.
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
          {isOpen && (
            <CorrectNumberForm
              current={current}
              busy={busy}
              setBusy={setBusy}
              onCancel={onCancel}
              onConfirm={onConfirm}
            />
          )}
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

function CorrectNumberForm({
  current,
  busy,
  setBusy,
  onCancel,
  onConfirm,
}: Omit<CorrectNumberDialogProps, 'isOpen'> & { busy: boolean; setBusy: (busy: boolean) => void }) {
  const [number, setNumber] = useState('');
  const [reason, setReason] = useState('');
  const [numberError, setNumberError] = useState<string>();
  const [reasonError, setReasonError] = useState<string>();
  const [failure, setFailure] = useState<unknown>();
  const numberField = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const reasonField = useRef<HTMLInputElement & HTMLTextAreaElement>(null);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    // Rendered in a portal: a submit must not reach the editor's own form.
    event.stopPropagation();
    if (busy) return;
    const corrected = normalizeIncidentNumber(number);
    const trimmed = reason.trim();
    const badNumber =
      incidentNumberProblem(number) ??
      (corrected === current ? `${corrected} is already this report's incident number.` : undefined);
    const badReason = !trimmed
      ? reasonRequired
      : trimmed.length > numberCorrectionReasonMaxLength
        ? `The reason can't be longer than ${numberCorrectionReasonMaxLength} characters.`
        : undefined;
    setNumberError(badNumber);
    setReasonError(badReason);
    if (badNumber || badReason) {
      (badNumber ? numberField : reasonField).current?.focus();
      return;
    }
    setBusy(true);
    setFailure(undefined);
    try {
      await onConfirm(corrected, trimmed);
    } catch (e) {
      const refused = fieldsOf(e);
      if (refused.number || refused.reason) {
        setNumberError(refused.number);
        setReasonError(refused.reason);
        (refused.number ? numberField : reasonField).current?.focus();
      } else {
        setFailure(e); // another refusal, offline, the server failing: keep what was typed, so it can be sent again
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <form onSubmit={(e) => void submit(e)} noValidate>
      <Heading slot="title" className={styles.title}>
        Correct the incident number
      </Heading>
      <div className={styles.body}>
        <p>
          The report is now {current}. The corrected number replaces it everywhere the report is shown and in what is
          reported to the state. The number it replaces and your reason are kept on the report and in the audit trail.
        </p>
        <TextField
          label="Corrected incident number"
          isRequired
          // The dialog opens to ask for the number: focus starts there (WAI-ARIA APG dialog pattern).
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          inputRef={numberField}
          value={number}
          onChange={(value) => {
            setNumber(value.toUpperCase());
            if (numberError) setNumberError(undefined);
          }}
          mono
          maxLength={correctedNumberMaxLength}
          autoCapitalize="characters"
          spellCheck={false}
          error={numberError}
          description={`Letters A to Z, digits and hyphens, up to ${correctedNumberMaxLength} characters.`}
        />
        <TextField
          label="Why are you correcting it?"
          isRequired
          multiline
          rows={3}
          inputRef={reasonField}
          value={reason}
          onChange={(value) => {
            setReason(value);
            if (reasonError) setReasonError(undefined);
          }}
          maxLength={numberCorrectionReasonMaxLength}
          error={reasonError}
          description={`Up to ${numberCorrectionReasonMaxLength} characters.`}
        />
        {failure !== undefined && <ProblemMessage error={failure} action="Could not correct the incident number" />}
      </div>
      <div className={styles.actions}>
        <Button onPress={onCancel} isDisabled={busy}>
          Cancel
        </Button>
        <Button variant="primary" type="submit" isDisabled={busy}>
          {busy ? 'Correcting…' : 'Correct number'}
        </Button>
      </div>
    </form>
  );
}

/**
 * What a refusal says about each field: the validator's errors by property (`IncidentNumber`, `Reason`), or the domain's
 * `incident.number.*` codes about what was typed (a reason's end in `reason-required` or `reason-too-long`). Empty for any
 * other refusal, a state one (deleted, voided, archived, read only) included, which is not about what was typed.
 */
function fieldsOf(error: unknown): { number?: string; reason?: string } {
  if (!(error instanceof ApiProblem)) return {};
  if (error.code === ProblemCodes.validation) {
    const errors = error.problem.errors ?? {};
    const find = (name: string) => {
      const key = Object.keys(errors).find((k) => k.toLowerCase() === name);
      return key ? errors[key]?.[0] : undefined;
    };
    return { number: find('incidentnumber'), reason: find('reason') };
  }
  const code = error.code ?? '';
  if (!code.startsWith('incident.number.')) return {};
  const message = error.problem.detail ?? error.message;
  if (code.startsWith('incident.number.reason')) return { reason: message };
  if (['deleted', 'voided', 'archived', 'read-only'].some((s) => code.endsWith(`.${s}`))) return {};
  return { number: message };
}
