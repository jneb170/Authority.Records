// Has the areas of the reports of some days worked out again, by the boundaries as they are now (roadmap 1.12, D22): for a mistake in a file, put
// right by putting another in force. Nothing else moves a report from the area it was given.
import { useState, type FormEvent } from 'react';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useIsOpen } from '../../components/useIsOpen';
import { rederiveReports, type AreaLayer } from './api';
import { placeErrors, type FieldErrors } from './formErrors';
import styles from './geofile.module.css';

type Field = 'from' | 'to' | 'reason';
/** AreaStampRun.ReasonMaxLength. */
const reasonMaxLength = 500;

export function RederiveDialog({
  layer,
  days,
  onCancel,
  onAsked,
}: {
  layer: AreaLayer;
  /** The days of the reports that have areas by other boundaries, when it is offered for them. */
  days?: { from: string; to: string } | undefined;
  onCancel: () => void;
  /** With how many of those reports the person may see. */
  onAsked: (reports: number) => void;
}) {
  const [from, setFrom] = useState(days?.from ?? '');
  const [to, setTo] = useState(days?.to ?? '');
  const [reason, setReason] = useState('');
  const [errors, setErrors] = useState<FieldErrors<Field>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const isOpen = useIsOpen();

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found: typeof errors = {};
    if (!from) found.from = 'Give the first day of the reports.';
    if (!to) found.to = 'Give the last day of the reports.';
    else if (from && to < from) found.to = 'The last day cannot be before the first.';
    if (!reason.trim()) found.reason = 'Say why the areas are worked out again.';
    setErrors(found);
    setProblem(undefined);
    if (Object.keys(found).length > 0) return;
    setSending(true);
    try {
      const { reports } = await rederiveReports(layer.id, { fromDate: from, toDate: to, reason: reason.trim() });
      if (isOpen.current) onAsked(reports);
    } catch (e) {
      const placed = placeErrors<Field>(
        e,
        { fromdate: 'from', todate: 'to', reason: 'reason' },
        { 'area.rederive-reason': 'reason', 'area.rederive-range': 'to' },
      );
      setErrors(placed.errors);
      if (!placed.isPlaced) setProblem(e);
    } finally {
      setSending(false);
    }
  };

  return (
    <FormDialog isOpen title={`Work out the reports' areas again`} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not ask for it" />}
        <p>
          Reports keep the area they were given when boundaries change. This gives the reports of the days below their
          area in {layer.name} again, by the boundaries now in force for each day. Use it to put a mistake right, not
          for a new map.
        </p>
        <div className={styles.days}>
          <TextField
            label="First day of the reports"
            type="date"
            isRequired
            value={from}
            onChange={setFrom}
            error={errors.from}
          />
          <TextField label="Last day" type="date" isRequired value={to} onChange={setTo} error={errors.to} />
        </div>
        <TextField
          label="Why"
          isRequired
          multiline
          rows={2}
          maxLength={reasonMaxLength}
          value={reason}
          onChange={setReason}
          description="It stays in the audit log: name no person and no report."
          error={errors.reason}
        />
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending}>
            Work out again
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
