// The days a page under a connection is about: its messages by day (PR 9), and what was sent against what is due (PR 15b).
import { useState, type FormEvent } from 'react';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { isCalendarDate } from '../admin/dates';
import { daysBetween } from './labels';
import styles from './messages.module.css';

/** Give it a `key` of the days shown, so it starts from them. */
export function DaysForm({
  from,
  to,
  most,
  submitLabel,
  isPending = false,
  onShow,
}: {
  from: string;
  to: string;
  /** The most days one read takes. */
  most: number;
  submitLabel: string;
  isPending?: boolean;
  onShow: (from: string, to: string) => void;
}) {
  const [first, setFirst] = useState(from);
  const [last, setLast] = useState(to);
  const [problem, setProblem] = useState<string>();
  const submit = (event: FormEvent) => {
    event.preventDefault();
    const days = isCalendarDate(first) && isCalendarDate(last) ? daysBetween(first, last) + 1 : 0;
    if (days < 1) setProblem('Enter two days, the last on or after the first.');
    else if (days > most) setProblem(`Choose at most ${most} days.`);
    else {
      setProblem(undefined);
      onShow(first, last);
    }
  };
  return (
    <form aria-label="Days to show" className={styles.filters} onSubmit={submit} noValidate>
      <TextField label="From" type="date" value={first} onChange={setFirst} />
      <TextField label="To" type="date" value={last} onChange={setLast} error={problem} />
      <div className={styles.actions}>
        <Button type="submit" isPending={isPending}>
          {submitLabel}
        </Button>
      </div>
    </form>
  );
}
