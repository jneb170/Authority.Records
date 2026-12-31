// The roles of the person screen (roadmap 1.3R, PR 7, R11): the standing ones, held for good in every agency of theirs and changed on
// the Users screen, then those given in this agency for dates, with who gave each and who changed it. What is over is folded: it is
// the history, kept for an audit. A standing role taken away on the Users screen leaves the same role given for dates standing, so
// both are listed.
import { useId, useState, type ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import type { AgencySettings } from '../../api/agency';
import { StandIn } from '../../components/Value';
import { formatInstantDate, utcInstant } from '../../time/zonedTime';
import type { PersonRoles as Roles, RoleAssignment } from './api';
import { endingWords, endsSoon, heldDays } from './dates';
import { lastChange, roleStateName, rolesInOrder } from './roleAssignment';
import styles from './person.module.css';

export function PersonRoles({
  roles,
  settings,
  actions,
}: {
  roles: Roles;
  /** Undefined where they could not be read: the days a role was given on, and what ends soon, are then left out, and said to be. */
  settings: AgencySettings | undefined;
  /**
   * What the reader may do to a role given for dates that is not over (PersonRoleChanges.tsx); left out for a reader who only reads.
   * Who changes these changes the roles held for good too, on the Users screen.
   */
  actions?: (assignment: RoleAssignment) => ReactNode;
}) {
  const { held, over } = rolesInOrder(roles.assignments);
  const name = roles.displayName;
  const row = (a: RoleAssignment) => (
    <AssignmentRow key={a.id} assignment={a} today={roles.today} settings={settings} actions={actions} />
  );
  return (
    <>
      {roles.standingRoles.length + held.length === 0 ? (
        <p className={styles.note}>{name} holds no role in this agency.</p>
      ) : (
        <ul className={styles.rows} aria-label={`Roles of ${name}`}>
          {roles.standingRoles.map((r) => (
            <li key={r.role} className={styles.row}>
              <div className={styles.rowText}>
                <h3 className={styles.rowTitle}>{r.displayName}</h3>
                <p className={styles.rowLine}>
                  For good, in every agency of theirs.
                  {actions && (
                    <>
                      {' '}
                      Changed on <Link to="/admin/users">Users</Link>.
                    </>
                  )}
                </p>
                {r.isRetired && <Inactive />}
              </div>
            </li>
          ))}
          {held.map(row)}
        </ul>
      )}
      {over.length > 0 && <Earlier count={over.length}>{over.map(row)}</Earlier>}
      {!settings && roles.assignments.length > 0 && (
        <p className={styles.note}>
          The agency’s settings could not be read, so the days these were given on and which end soon are not shown.
        </p>
      )}
    </>
  );
}

const Inactive = () => <p className={styles.rowLine}>The agency has retired this role: it gives nothing now.</p>;

function AssignmentRow({
  assignment: a,
  today,
  settings,
  actions,
}: {
  assignment: RoleAssignment;
  today: string;
  settings: AgencySettings | undefined;
  actions: ((assignment: RoleAssignment) => ReactNode) | undefined;
}) {
  // A day is the agency's: without its time zone none is said, rather than another zone's.
  const on = (utc: string) => (settings ? ` on ${formatInstantDate(utcInstant(utc), settings.timeZoneId)}` : '');
  const running = a.state === 'Current' || a.state === 'Upcoming';
  const ending = running && endsSoon(a.endsOn, today, settings?.assignmentEndingNoticeDays ?? 0) ? a.endsOn : null;
  const change = lastChange(a);
  return (
    <li className={styles.row}>
      <div className={styles.rowText}>
        <h3 className={styles.rowTitle}>{a.displayName}</h3>
        <p className={styles.rowLine}>
          {roleStateName[a.state]} · <span className={styles.value}>{heldDays(a)}</span>
          {ending && (
            <>
              {' '}
              <span className={styles.soon}>{endingWords(ending, today)}</span>
            </>
          )}
        </p>
        <p className={styles.rowLine}>
          Given {by(a.assignedBy)}
          {on(a.assignedAtUtc)}
          {change && a.changedAtUtc && (
            <>
              . {change} {by(a.changedBy)}
              {on(a.changedAtUtc)}
            </>
          )}
          .
        </p>
        {a.isInactive && running && <Inactive />}
      </div>
      {actions && running && <div className={styles.rowActions}>{actions(a)}</div>}
    </li>
  );
}

/** Who did it; the server says nobody for an account that is gone or has no name. */
const by = (name: string | null) => (name ? `by ${name}` : 'by somebody no longer named');

function Earlier({ count, children }: { count: number; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  return (
    <details className={styles.earlier} open={open} onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary id={id}>
        {count === 1 ? '1 role that is over' : `${count} roles that are over`}
        <StandIn className={styles.count}>ended, revoked or cancelled</StandIn>
      </summary>
      {open && (
        <ul className={styles.rows} aria-labelledby={id}>
          {children}
        </ul>
      )}
    </details>
  );
}
