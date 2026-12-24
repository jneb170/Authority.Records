// "Send a period again" (roadmap 1G.0 PR 14): the arrests of some days, looked at again as they are now, when the other system lost what it
// was sent or never had it. For who both carries court orders out and reads the register of them (the owner's ruling of 23 December 2026).
import { useRef, useState, type FormEvent } from 'react';
import { Button } from '../../components/Button';
import { CheckboxField, TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import type { Delivery } from './deliveries';
import { sendAgainMostDays, sendPeriodAgain } from './ledger';
import styles from './interfaces.module.css';

/** Days from one calendar date to another, both counted. */
const daysCounted = (from: string, to: string) => (Date.parse(to) - Date.parse(from)) / 86_400_000 + 1;

/** Mounted while it is open, so the next one starts empty. */
export function PeriodAgainDialog({
  delivery,
  onCancel,
  onSent,
}: {
  delivery: Delivery;
  onCancel: () => void;
  onSent: (records: number) => void;
}) {
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [also, setAlso] = useState(false);
  const [tried, setTried] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const form = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(form);

  const fromError = from === '' ? 'Enter the first day.' : undefined;
  const toError =
    to === ''
      ? 'Enter the last day.'
      : from !== '' && to < from
        ? 'The last day is before the first.'
        : from !== '' && daysCounted(from, to) > sendAgainMostDays
          ? `Choose ${sendAgainMostDays} days at most.`
          : undefined;

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setTried(true);
    if (busy) return;
    if (fromError || toError) {
      focusFirstInvalid();
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      const { records } = await sendPeriodAgain(delivery.connectionId, from, to, also);
      onSent(records);
    } catch (error) {
      setProblem(error);
      setBusy(false);
    }
  };

  return (
    <FormDialog isOpen title="Send a period again" onCancel={() => !busy && onCancel()}>
      <form ref={form} onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p className={styles.note}>
          The arrests of these days go to {delivery.connectionName} as they are now. What may not leave is held back.
          One that a court sealed or that is held for an order is left out and never counted.
        </p>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not send them again" />}
        <TextField
          label="From"
          description="The day of the arrest"
          type="date"
          isRequired
          value={from}
          onChange={setFrom}
          error={tried ? fromError : undefined}
        />
        <TextField
          label="To"
          description={`${sendAgainMostDays} days at most`}
          type="date"
          isRequired
          value={to}
          onChange={setTo}
          error={tried ? toError : undefined}
        />
        <CheckboxField
          label="Also the ones they already have"
          description="Tick it when the other system lost what it was sent. Otherwise only what it does not have goes."
          isSelected={also}
          onChange={setAlso}
        />
        <div className={styles.dialogActions}>
          <Button onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isPending={busy}>
            Send again
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
