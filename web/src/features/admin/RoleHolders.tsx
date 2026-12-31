// Who holds a role in the agency (roadmap 1.3R, PR 7, R11): today, or on a later day somebody asks about. A line for each person, with
// every way they hold it: for good, given on the Users screen, or for dates, given on their own page. For whoever edits roles
// (admin.roles), who gives none, and whoever reviews access (audit.read). Each read is a row of the audit log.
import { useId, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { roleHoldersQuery, type Reader, type RoleHolder } from './api';
import { endingWords, endsSoon, formatDate, heldDays, isCalendarDate, todayIn } from './dates';
import { count } from './roleWords';
import personStyles from './person.module.css';
import styles from './roles.module.css';

/** How many people are listed until the rest is asked for. */
export const firstHolders = 10;

interface Holder {
  userId: string;
  displayName: string;
  isActive: boolean;
  /** Each way they hold it: somebody given a role for dates may have it for good as well. */
  ways: RoleHolder[];
}

export function byPerson(holders: readonly RoleHolder[]): Holder[] {
  const people = new Map<string, Holder>();
  for (const h of holders) {
    const person = people.get(h.userId);
    if (person) person.ways.push(h);
    else people.set(h.userId, { userId: h.userId, displayName: h.displayName, isActive: h.isActive, ways: [h] });
  }
  return [...people.values()];
}

export function RoleHolders({ roleKey, reader }: { roleKey: string; reader: Reader }) {
  const user = useCurrentUser();
  const canOpen = [Permissions.adminOrg, Permissions.adminUsers, Permissions.auditRead].some((p) =>
    hasPermission(user, p),
  );
  const settings = useAgencySettings();
  // The day asked about; null is the agency's today, whichever day that is when it is read. With it, the today the
  // server answered when it was asked, for a reader whose role may not read the agency's zone (config.read).
  const [asked, setAsked] = useState<{ on: string; today: string }>();
  const on = asked?.on ?? null;
  const [all, setAll] = useState(false);
  const holders = useQuery(roleHoldersQuery(roleKey, on, reader));
  const headingId = useId();
  const people = byPerson(holders.data?.holders ?? []);
  const shown = all ? people : people.slice(0, firstHolders);
  const notice = settings.data?.assignmentEndingNoticeDays ?? 0;
  const today = settings.data ? todayIn(settings.data.timeZoneId) : (asked?.today ?? holders.data?.on);
  // Not `error`, which a later read of a query with no data clears.
  const withoutSettings = !settings.data && settings.isFetched;

  return (
    <section aria-labelledby={headingId} className={styles.panel}>
      <div className={styles.panelHead}>
        <h2 id={headingId}>Who holds it</h2>
        {on !== null && <Button onPress={() => setAsked(undefined)}>Back to today</Button>}
      </div>
      {holders.error ? (
        <ProblemMessage error={holders.error} action="Could not load who holds the role" />
      ) : !holders.data ? (
        <p role="status">Loading who holds it…</p>
      ) : (
        <>
          <p role="status">
            {people.length === 0 ? 'Nobody' : count(people.length, 'person', 'people')}{' '}
            {on === null ? 'today' : `on ${formatDate(on)}`}
          </p>
          {withoutSettings && on === null && people.length > 0 && (
            <p className={personStyles.note}>
              The agency’s settings could not be read, so which of these end soon is not shown.
            </p>
          )}
          {people.length > 0 && (
            <ul className={styles.list} aria-labelledby={headingId}>
              {shown.map((p) => (
                <li key={p.userId}>
                  {canOpen ? (
                    <Link className="standaloneLink" to="/admin/personnel/$userId" params={{ userId: p.userId }}>
                      {p.displayName}
                    </Link>
                  ) : (
                    <span className={personStyles.value}>{p.displayName}</span>
                  )}
                  {!p.isActive && <span className={personStyles.count}>inactive account</span>}
                  {p.ways.map((way) => (
                    <span key={way.assignmentId ?? 'standing'} className={personStyles.rowLine}>
                      {heldDays(way)}{' '}
                      {on === null && endsSoon(way.endsOn, holders.data.on, notice) && (
                        <span className={personStyles.soon}>{endingWords(way.endsOn, holders.data.on)}</span>
                      )}
                    </span>
                  ))}
                </li>
              ))}
            </ul>
          )}
          {people.length > firstHolders && (
            <div className={styles.actions}>
              <Button onPress={() => setAll(!all)}>{all ? 'Show fewer' : `Show all ${people.length}`}</Button>
            </div>
          )}
        </>
      )}
      {today !== undefined && <AnotherDay today={today} onAsk={(day) => setAsked({ on: day, today })} />}
    </section>
  );
}

/** Asked with a button, not as the date is typed: each day read is a row of the audit log. */
function AnotherDay({ today, onAsk }: { today: string; onAsk: (day: string) => void }) {
  const [day, setDay] = useState('');
  const [error, setError] = useState<string>();
  const ask = (e: FormEvent) => {
    e.preventDefault();
    if (!isCalendarDate(day)) setError('Enter a day.');
    else if (day < today) setError('Enter today or a later day. The audit log has who held it before.');
    else {
      setError(undefined);
      onAsk(day);
    }
  };
  return (
    <details className={styles.module}>
      <summary>On a later day</summary>
      <form onSubmit={ask} noValidate className={personStyles.inline}>
        <TextField label="Day" type="date" value={day} onChange={setDay} error={error} />
        <Button type="submit">Show who holds it then</Button>
      </form>
    </details>
  );
}
