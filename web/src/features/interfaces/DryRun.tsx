// "Try it on past arrests" (roadmap 1G.0 PR 14, D26): what the rule as it stands on the page would have sent over some days, and
// what it would have held back and why. It sends nothing. Only the arrests the person may open are listed; the others are counted, but for
// those that carry a court's mark, which the server counts to nobody who may not be told of the order. Whoever does not carry out
// court orders and read their register is told, each time and whether or not there is one, that orders are left out of the answer:
// nothing here may say that a court order is on an arrest.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatDate, isCalendarDate } from '../admin/dates';
import type { Connection } from './api';
import { daysBetween } from './labels';
import { count } from './messages';
import { dryRunMostDays, dryRunQuery, type DryRun as Run, type SentType, type Terms, type WouldBeSent } from './rules';
import { addDays } from './traffic';
import shared from './interfaces.module.css';
import messages from './messages.module.css';
import styles from './rules.module.css';

export function DryRun({
  connection,
  type,
  prefix,
  terms,
  today,
}: {
  connection: Connection;
  type: SentType;
  prefix: string;
  /** The rule on the page, saved or not. */
  terms: Terms;
  today: string;
}) {
  const [first, setFirst] = useState(() => addDays(today, 1 - dryRunMostDays));
  const [last, setLast] = useState(today);
  const [problem, setProblem] = useState<string>();
  const [asked, setAsked] = useState<Run | 'rule changed'>();
  const [attempt, setAttempt] = useState(0);
  // For good: were the answer only hidden, choosing the old rule again would ask the server, and take the focus, with nobody pressing "Try it".
  if (typeof asked === 'object' && (asked.trigger !== terms.trigger || asked.facilityId !== terms.facilityId))
    setAsked('rule changed');

  const submit = (event: FormEvent) => {
    event.preventDefault();
    const days = isCalendarDate(first) && isCalendarDate(last) ? daysBetween(first, last) + 1 : 0;
    if (days < 1) setProblem('Enter two days, the last on or after the first.');
    else if (days > dryRunMostDays) setProblem(`Choose at most ${dryRunMostDays} days.`);
    else {
      setProblem(undefined);
      setAttempt((n) => n + 1);
      setAsked({ type: type.key, trigger: terms.trigger, facilityId: terms.facilityId, from: first, to: last });
    }
  };

  return (
    <section aria-labelledby={`${type.key}-try`} className={shared.section}>
      <h2 id={`${type.key}-try`}>{prefix}Try it on past arrests</h2>
      <p className={shared.note}>
        Counts what the rule on this page would have sent, by the arrests as they are today. It sends nothing, and the
        rule need not be saved.
      </p>
      <form aria-label="Days to try" className={messages.filters} onSubmit={submit} noValidate>
        <TextField label="Arrests from" type="date" value={first} onChange={setFirst} />
        <TextField label="To" type="date" value={last} onChange={setLast} error={problem} />
        <div className={messages.actions}>
          <Button type="submit">Try it</Button>
        </div>
      </form>
      {asked === 'rule changed' && <p className={shared.note}>The rule was changed since: try it again.</p>}
      {typeof asked === 'object' && <Answer key={attempt} connection={connection} run={asked} attempt={attempt} />}
    </section>
  );
}

function Answer({ connection, run, attempt }: { connection: Connection; run: Run; attempt: number }) {
  const { data, error } = useQuery(dryRunQuery(connection.id, run, attempt));
  const shown = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (data || error) shown.current?.focus();
  }, [data, error]);
  if (error)
    return (
      <div ref={shown} tabIndex={-1}>
        <ProblemMessage error={error} action="Could not try the rule" />
      </div>
    );
  if (!data) return <p role="status">Looking at the arrests of these days…</p>;
  return (
    <div ref={shown} tabIndex={-1} className={styles.answer}>
      <p className={styles.total}>{totals(data)}</p>
      {data.notMatched > 0 && (
        <p className={shared.note}>
          {arrests(data.notMatched)} of these days {data.notMatched === 1 ? 'is' : 'are'} not for this rule: without a
          person or a charge, not on the way to that jail, or not at the point the rule waits for.
        </p>
      )}
      {data.reasons.length > 0 && (
        <>
          <h3>Why {data.withheld === 1 ? 'it is' : 'they are'} held back</h3>
          <ul className={styles.reasons}>
            {data.reasons.map((r) => (
              <li key={r.reason}>
                {r.label}: {count(r.records)}
              </li>
            ))}
          </ul>
        </>
      )}
      {data.releaseTable === null && (
        <p className={shared.note}>
          Your state’s release rules are not in this release, so whatever they could speak to is held back.
        </p>
      )}
      {data.courtOrdersLeftOut && (
        <p className={shared.note}>
          Some or all court orders are left out of this answer, whether or not there are any: only who carries orders
          out and reads their register is told of every one. An order can hold back an arrest that is counted here as
          sent, and an arrest that a court has marked is not counted at all.
        </p>
      )}
      {data.records.length > 0 && (
        <DataTable
          label="Arrests the rule is for, newest first"
          columns={columns}
          rows={data.records}
          rowKey={(r) => r.recordId}
        />
      )}
      {data.notListed > 0 && (
        <p className={shared.note}>
          {count(data.notListed)} more {data.notListed === 1 ? 'is' : 'are'} counted and not listed
          {data.records.length ? '' : ' here'}: you may not open {data.notListed === 1 ? 'it' : 'them'}, or the list is
          full.
        </p>
      )}
    </div>
  );
}

const arrests = (n: number) => `${count(n)} ${n === 1 ? 'arrest' : 'arrests'}`;

/** "From Dec 1, 2026 to Dec 24, 2026, this rule would have sent 41 arrests and held back 2." */
function totals(data: WouldBeSent): string {
  const days =
    data.from === data.to ? `On ${formatDate(data.from)}` : `From ${formatDate(data.from)} to ${formatDate(data.to)}`;
  if (data.sent + data.withheld === 0) return `${days}, no arrest is one this rule is for.`;
  return `${days}, this rule would have sent ${arrests(data.sent)} and held back ${data.withheld ? count(data.withheld) : 'none'}.`;
}

const columns: DataColumn<WouldBeSent['records'][number]>[] = [
  {
    id: 'arrest',
    header: 'Arrest',
    cell: (r) => (
      <Link to="/arrests/$arrestId" params={{ arrestId: r.recordId }} className="standaloneLink">
        {r.recordNumber}
      </Link>
    ),
    isRowHeader: true,
    phone: 'title',
    width: 10,
  },
  { id: 'answer', header: 'What would happen', cell: (r) => (r.sent ? 'Sent' : 'Held back'), width: 9 },
  { id: 'why', header: 'Why', cell: (r) => r.reasons.map((x) => x.label).join('; ') || '—', wraps: true, width: 18 },
];
