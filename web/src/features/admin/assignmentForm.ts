// A unit assignment as the administrator enters it on the person screen (roadmap 1.3R, PR 2b), checked as the server
// checks it (AssignUserValidator and Personnel.Assign; EndAssignmentCommand and Personnel.End). The schemas check only
// what needs no server: the server stays the authority on the rest (an inactive unit or shift, two primary assignments on
// one day, nobody changing their own assignments, an assignment that has already ended) and words each refusal itself.
// Dates are agency-local calendar dates (`yyyy-MM-dd`), an end date the assignment's last day; compared as text, which
// orders them as the calendar does.
import { z } from 'zod';
import type { AssignUserRequest, EndAssignmentRequest, UnitAssignment, Unconfirmed } from './api';
import { formatDate, isCalendarDate } from './dates';
import type { FieldErrors } from './structureForms';

/** AssignmentPosition: a member of the unit, or its supervisor. */
export const AssignmentPosition = { Member: 0, Supervisor: 1 } as const;
/** AssignmentKind: one primary assignment a day at most; temporary ones beside it. */
export const AssignmentKind = { Primary: 0, Temporary: 1 } as const;

export const positionName = (position: number) =>
  position === AssignmentPosition.Supervisor ? 'Supervisor' : 'Member';
export const kindName = (kind: number) => (kind === AssignmentKind.Temporary ? 'Temporary' : 'Primary');

/** The shift choice meaning "no shift" (a shiftId of null). */
export const NO_SHIFT = 'none';

export interface AssignmentValues {
  /** A unit's id, or "" before one is chosen. */
  unit: string;
  /** AssignmentPosition as the select's key: "0" a member, "1" a supervisor. */
  position: string;
  /** AssignmentKind as the select's key: "0" primary, "1" temporary. */
  kind: string;
  /** A shift's id, or NO_SHIFT. */
  shift: string;
  startsOn: string;
  /** "" for an assignment with no end. */
  endsOn: string;
}

const day = (message: string) => z.string().refine(isCalendarDate, message);

const assignmentSchema = z
  .object({
    unit: z.string().min(1, 'Choose a unit.'),
    position: z.enum(['0', '1'], { error: 'Choose member or supervisor.' }),
    kind: z.enum(['0', '1'], { error: 'Choose primary or temporary.' }),
    shift: z.string(),
    startsOn: day('Enter the day the assignment starts.'),
    endsOn: z.union([z.literal(''), day('Enter the last day of the assignment, or leave it empty.')]),
  })
  .refine((v) => !v.endsOn || !isCalendarDate(v.startsOn) || v.endsOn >= v.startsOn, {
    path: ['endsOn'],
    message: 'An assignment ends on or after the day it starts.',
  });

function issuesOf<K extends string>(result: z.ZodSafeParseResult<unknown>): FieldErrors<K> {
  const errors: FieldErrors<K> = {};
  if (result.success) return errors;
  for (const issue of result.error.issues) {
    const key = String(issue.path[0]) as K;
    errors[key] ??= issue.message;
  }
  return errors;
}

export const checkAssignment = (v: AssignmentValues) => issuesOf<keyof AssignmentValues>(assignmentSchema.safeParse(v));

/** A new assignment's values: a primary member from the agency's today, with no shift and no end. */
export function assignmentValues(today: string): AssignmentValues {
  return {
    unit: '',
    position: String(AssignmentPosition.Member),
    kind: String(AssignmentKind.Primary),
    shift: NO_SHIFT,
    startsOn: today,
    endsOn: '',
  };
}

export function toAssignUser(v: AssignmentValues): Unconfirmed<AssignUserRequest> {
  return {
    unitId: v.unit,
    position: Number(v.position),
    kind: Number(v.kind),
    shiftId: v.shift === NO_SHIFT ? null : v.shift,
    startsOn: v.startsOn,
    endsOn: v.endsOn || null,
  };
}

/** The validator's property names (and the route's own lower-case ones) to the dialog's fields. */
export const assignmentServerFields: Record<string, keyof AssignmentValues> = {
  unitId: 'unit',
  position: 'position',
  kind: 'kind',
  shiftId: 'shift',
  startsOn: 'startsOn',
  endsOn: 'endsOn',
};

export interface EndValues {
  endsOn: string;
}

/** The end of an assignment: a day, on or after the day it starts. */
export function checkEnd(v: EndValues, assignment: Pick<UnitAssignment, 'startsOn'>): FieldErrors<keyof EndValues> {
  if (!isCalendarDate(v.endsOn)) return { endsOn: 'Enter the last day of the assignment.' };
  if (v.endsOn < assignment.startsOn)
    return { endsOn: `It starts on ${formatDate(assignment.startsOn)}: end it on that day or later.` };
  return {};
}

export const toEndAssignment = (
  v: EndValues,
  a: Pick<UnitAssignment, 'version'>,
): Unconfirmed<EndAssignmentRequest> => ({ endsOn: v.endsOn, expectedVersion: a.version });

/** The route's and the validator's names for the end date. */
export const endServerFields: Record<string, keyof EndValues> = { endsOn: 'endsOn' };

export type AssignmentState = 'cancelled' | 'ended' | 'current' | 'future';

/** Where an assignment stands on the agency's today: cancelled, over, in force, or still to start. */
export function assignmentState(
  a: Pick<UnitAssignment, 'isCancelled' | 'startsOn' | 'endsOn'>,
  today: string,
): AssignmentState {
  if (a.isCancelled) return 'cancelled';
  if (a.endsOn && a.endsOn < today) return 'ended';
  return a.startsOn > today ? 'future' : 'current';
}

export const stateName: Record<AssignmentState, string> = {
  cancelled: 'Cancelled',
  ended: 'Ended',
  current: 'Current',
  future: 'Starts later',
};

/**
 * Whether the assignment can still be ended (Personnel.End): not cancelled, and not already over before today, whose
 * history stays as it is. An end may be any day from its start, a past one too.
 */
export const canEnd = (a: Pick<UnitAssignment, 'isCancelled' | 'startsOn' | 'endsOn'>, today: string) =>
  !a.isCancelled && !(a.endsOn && a.endsOn < today);

/** Whether the assignment can be cancelled (Personnel.Cancel): not cancelled, and starting today or later. */
export const canCancel = (a: Pick<UnitAssignment, 'isCancelled' | 'startsOn'>, today: string) =>
  !a.isCancelled && a.startsOn >= today;

/** "Jan 1, 2026 to Mar 31, 2026", or "From Jan 1, 2026" for one with no end. */
export function assignmentDates(a: Pick<UnitAssignment, 'startsOn' | 'endsOn'>): string {
  return a.endsOn ? `${formatDate(a.startsOn)} to ${formatDate(a.endsOn)}` : `From ${formatDate(a.startsOn)}`;
}

/**
 * The history newest first: by start, latest first, then primary before temporary, then by unit name and id, so two
 * assignments starting the same day always come in the same order (the server orders by start and kind only).
 */
export function inHistoryOrder(assignments: readonly UnitAssignment[]): UnitAssignment[] {
  return [...assignments].sort(
    (a, b) =>
      b.startsOn.localeCompare(a.startsOn) ||
      a.kind - b.kind ||
      a.unitName.localeCompare(b.unitName, 'en', { sensitivity: 'base' }) ||
      a.id.localeCompare(b.id),
  );
}
