// The roles somebody holds in the agency, as the person screen shows and changes them (roadmap 1.3R, PR 7): the standing ones, held
// for good in every agency of theirs, and those given here for dates (RoleAssignment.cs). The server says where each stands on the
// agency's today (`state`); dates are agency-local calendar dates (`yyyy-MM-dd`), a last day included, compared as text. What a form
// checks before it is sent is what the page already knows; the server is the authority on every rule and words what it refuses.
import { ApiProblem, ProblemCodes } from '../../api/problems';
import type { Affiliation, AssignRoleRequest, RoleAssignment, Unconfirmed } from './api';
import { dayAfter, formatDate, heldDays, isCalendarDate } from './dates';
import { serverErrors, type FieldErrors } from './structureForms';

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

type Days = Pick<RoleAssignment, 'startsOn' | 'endsOn'>;

/** The nearest last day an assignment can have: today, or its first day while it has yet to start. */
export const nearestLastDay = (a: Days, today: string) => (a.startsOn > today ? a.startsOn : today);

/** Whether its last day can still come nearer (RoleAssignment.End): a day set never moves later, and what is over never moves. */
export const canSetLastDay = (a: Days & Pick<RoleAssignment, 'state'>, today: string) =>
  !isOver(a) && (a.endsOn === null || a.endsOn > nearestLastDay(a, today));

/** Whether it can be stopped at once: it has started, and is not over. */
export const canRevoke = (a: Pick<RoleAssignment, 'state'>) => a.state === 'Current';

/** Whether it can be called off: before it starts, or on its first day. */
export const canCancelRole = (a: Pick<RoleAssignment, 'state' | 'startsOn'>, today: string) =>
  !isOver(a) && a.startsOn >= today;

export interface GiveRoleValues {
  /** A role's key, or "" before one is chosen. */
  role: string;
  startsOn: string;
  /** "" for a role with no last day. */
  endsOn: string;
}

/** The assignment of the same role that has one of these days already, the first of them; somebody has a role once on any day. */
export const sameRoleOn = (v: GiveRoleValues, assignments: readonly RoleAssignment[]) =>
  assignments
    .filter((a) => a.role === v.role && !isOver(a))
    .filter((a) => (a.endsOn === null || a.endsOn >= v.startsOn) && (!v.endsOn || a.startsOn <= v.endsOn))
    .sort((a, b) => a.startsOn.localeCompare(b.startsOn))[0];

/** A role to give, checked against today in the agency and the roles the person has: a refusal says what to enter instead. */
export function checkGiveRole(
  v: GiveRoleValues,
  today: string,
  assignments: readonly RoleAssignment[],
): FieldErrors<keyof GiveRoleValues> {
  const errors: FieldErrors<keyof GiveRoleValues> = {};
  if (!v.role) errors.role = 'Choose a role.';
  if (!isCalendarDate(v.startsOn)) errors.startsOn = 'Enter the first day.';
  else if (v.startsOn < today) errors.startsOn = `A role starts today, ${formatDate(today)}, or later.`;
  if (v.endsOn && !isCalendarDate(v.endsOn)) errors.endsOn = 'Enter the last day, or leave it empty.';
  else if (v.endsOn && !errors.startsOn && v.endsOn < v.startsOn)
    errors.endsOn = 'The last day is the first day or a later one.';
  if (Object.keys(errors).length > 0) return errors;
  const other = sameRoleOn(v, assignments);
  if (!other) return errors;
  return {
    role: other.endsOn
      ? `They have this role ${daysInWords(other)}: give it from ${formatDate(dayAfter(other.endsOn))}, or change that one first.`
      : `They have this role ${daysInWords(other)}: set its last day first.`,
  };
}

/** An assignment's days inside a sentence: "from Dec 1, 2026 to Dec 15, 2026", "on Dec 9, 2026", "from Dec 1, 2026 with no last day". */
export function daysInWords(a: Days): string {
  if (a.endsOn === null) return `from ${formatDate(a.startsOn)} with no last day`;
  return a.startsOn === a.endsOn ? `on ${heldDays(a)}` : `from ${heldDays(a)}`;
}

export const toAssignRole = (v: GiveRoleValues): Unconfirmed<AssignRoleRequest> => ({
  role: v.role,
  startsOn: v.startsOn,
  endsOn: v.endsOn || null,
});

/** A last day, checked: no earlier than it can be, and nearer than it is, since the same day changes nothing. */
export function checkLastDay(endsOn: string, a: Days, today: string): string | undefined {
  if (!isCalendarDate(endsOn)) return 'Enter the last day.';
  const nearest = nearestLastDay(a, today);
  if (endsOn < nearest)
    return a.startsOn > today
      ? `It starts on ${formatDate(a.startsOn)}: its last day is that day or a later one.`
      : `The last day is today, ${formatDate(today)}, or later. To stop the role at once, revoke it.`;
  if (a.endsOn === endsOn) return 'That is its last day already.';
  if (a.endsOn && endsOn > a.endsOn)
    return `It already ends on ${formatDate(a.endsOn)}. For longer, give the role again from ${formatDate(dayAfter(a.endsOn))}.`;
  return undefined;
}

/** The refusals that are about one field, by their code: the store's rules of the days, and a role retired meanwhile. */
const giveRefusals: Record<string, keyof GiveRoleValues> = {
  'role-assignment.past-start': 'startsOn',
  'role-assignment.dates': 'endsOn',
  'role-assignment.overlap': 'role',
  [ProblemCodes.roleRetired]: 'role',
};
const lastDayRefusals: Record<string, 'endsOn'> = {
  'role-assignment.past-end': 'endsOn',
  'role-assignment.dates': 'endsOn',
  'role-assignment.later-end': 'endsOn',
};

/** What a refusal says of a form's fields: the validator's messages, or one of these codes; undefined for any other. */
function refusedFields<K extends string>(problem: unknown, names: Record<string, K>, codes: Record<string, K>) {
  if (problem instanceof ApiProblem && problem.code) {
    const field = codes[problem.code];
    if (field) return { fields: { [field]: problem.message } as FieldErrors<K>, other: [] as string[] };
  }
  return serverErrors(problem, names);
}

export const giveRoleRefusal = (problem: unknown) =>
  refusedFields<keyof GiveRoleValues>(problem, { role: 'role', startsOn: 'startsOn', endsOn: 'endsOn' }, giveRefusals);
export const lastDayRefusal = (problem: unknown) =>
  refusedFields(problem, { endsOn: 'endsOn' } as const, lastDayRefusals);
