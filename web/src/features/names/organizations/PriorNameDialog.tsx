// "Keep the old name as a prior name?" (roadmap 1.13 PR 5b, D6): asked when an organization's details are saved with a
// new name. Keeping it adds the old name, in the same save, as a prior name used until the date given, so the rename and
// its history cannot part; not keeping it saves the rename alone, as before. The server decides: it refuses a date after
// the agency's today, and the whole save when the agency has no prior-name type switched on.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Button } from '../../../components/Button';
import { FormDialog } from '../../../components/FormDialog';
import { TextField } from '../../../components/fields';
import names from '../names.module.css';

/** What the screen checks before sending the date (the server checks again). */
export function checkPriorNameUntil(until: string, today: string): string | undefined {
  if (!until) return 'Enter the last day the old name was used, or choose not to keep it.';
  if (until > today) return 'The date cannot be after today.';
  return undefined;
}

export function PriorNameDialog({
  oldName,
  newName,
  today,
  onKeep,
  onDiscard,
  onCancel,
  onActivity,
}: {
  oldName: string;
  newName: string;
  /** The agency's calendar date (YYYY-MM-DD): the default, and the latest date allowed. */
  today: string;
  /** Save, keeping the old name as a prior name used until this date. */
  onKeep: (until: string) => void;
  /** Save the new name without keeping the old one. */
  onDiscard: () => void;
  onCancel: () => void;
  /** Keeps the record's lock alive while the date is being chosen. */
  onActivity: () => void;
}) {
  const [until, setUntil] = useState(today);
  const [error, setError] = useState<string>();
  const formRef = useRef<HTMLFormElement>(null);
  // Mounted when it asks: the date takes the focus (the dialog pattern), with today ready to accept.
  useEffect(() => {
    formRef.current?.querySelector<HTMLElement>('input')?.focus();
  }, []);
  const submit = (event: FormEvent) => {
    event.preventDefault();
    const found = checkPriorNameUntil(until, today);
    setError(found);
    if (found) {
      formRef.current?.querySelector<HTMLElement>('input')?.focus();
      return;
    }
    onKeep(until);
  };
  return (
    <FormDialog isOpen title="Keep the old name as a prior name?" onCancel={onCancel}>
      <form ref={formRef} onSubmit={submit} noValidate className={names.dialogForm}>
        <p>
          The organization is being renamed from <strong>{oldName}</strong> to <strong>{newName}</strong>. Keeping the
          old name lists it under Names over time, so a search for it still finds this record.
        </p>
        <TextField
          label="Old name used until"
          type="date"
          value={until}
          onChange={(value) => {
            setUntil(value);
            setError(undefined);
            onActivity();
          }}
          description="The last day the organization went by the old name."
          error={error}
        />
        <div className={names.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button onPress={onDiscard}>Save without keeping it</Button>
          <Button variant="primary" type="submit">
            Keep it and save
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
