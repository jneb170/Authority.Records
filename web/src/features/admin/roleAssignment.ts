// The roles somebody holds in the agency, as the person screen shows them (roadmap 1.3R, PR 7): the standing ones, held for good in
// every agency of theirs, and those given here for dates (RoleAssignment.cs). The server says where each stands on the agency's
// today (`state`); dates are agency-local calendar dates (`yyyy-MM-dd`), a last day included, compared as text.
import type { Affiliation, RoleAssignment } from './api';

type State = RoleAssignment['state'];

/** The unit assignments' words for the same states (assignmentForm.ts), and one more: a role is stopped at once, a unit is not. */
export const roleStateName: Record<State, string> = {
  Current: 'Current',
  Upcoming: 'Starts later',
  Ended: 'Ended',
  Revoked: 'Revoked',
  Cancelled: 'Cancelled',
};

/** Whether an assignment is over: what is over is never changed, and is kept for the history. */
export const isOver = (a: Pick<RoleAssignment, 'state'>) => a.state !== 'Current' && a.state !== 'Upcoming';

/**
 * The assignments held now, then those still to start, the nearest first; and apart from them what is over, latest first. By name
 * and id where the days are the same, so the order never changes between two reads.
 */
export function rolesInOrder(assignments: readonly RoleAssignment[]) {
  const byName = (a: RoleAssignment, b: RoleAssignment) =>
    a.displayName.localeCompare(b.displayName, 'en', { sensitivity: 'base' }) || a.id.localeCompare(b.id);
  const held = assignments
    .filter((a) => !isOver(a))
    .sort(
      (a, b) =>
        Number(a.state === 'Upcoming') - Number(b.state === 'Upcoming') ||
        a.startsOn.localeCompare(b.startsOn) ||
        byName(a, b),
    );
  const over = assignments.filter(isOver).sort((a, b) => b.startsOn.localeCompare(a.startsOn) || byName(a, b));
  return { held, over };
}

/** What whoever changed an assignment last did: the state says it, and a change that left it running set its last day. */
export function lastChange(a: Pick<RoleAssignment, 'state' | 'changedAtUtc'>): string | undefined {
  if (!a.changedAtUtc) return undefined;
  if (a.state === 'Revoked') return 'Revoked';
  if (a.state === 'Cancelled') return 'Cancelled';
  return 'Last day set';
}

/** Whether somebody is agency personnel (R27, CJIS IA-4(4)), in words; null while nobody has said. */
export const affiliationName = (affiliation: Affiliation) =>
  affiliation === 'Agency' ? 'Agency personnel' : affiliation === 'NonAgency' ? 'Not agency personnel' : notSaid;
/** The app's word for a marker nobody has set: quiet, never in the value look. */
export const notSaid = 'Not said yet';
