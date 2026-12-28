// What an administrator types for a unit, a unit's default restriction and a shift, checked as the server checks it
// (CreateOrgUnitValidator, UpdateOrgUnitValidator and OrgUnit's limits; SetUnitDefaultRestrictionValidator; Shift and
// OrganizationApiEndpoints.TimeOfDay). The schemas check only what needs no server; the server stays the authority, and a
// refusal it words is shown as it words it (on its field for a 400 `validation`, else a ProblemMessage).
import { z } from 'zod';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import type {
  CreateShiftRequest,
  CreateUnitRequest,
  OrgUnit,
  SetDefaultRestrictionRequest,
  Shift,
  Unconfirmed,
  UpdateShiftRequest,
  UpdateUnitRequest,
} from './api';

/** OrgUnit.NameMaxLength, CodeMaxLength, TypeLabelMaxLength, DefaultRestrictionReasonMaxLength; Shift.NameMaxLength. */
export const limits = { unitName: 100, unitCode: 40, typeLabel: 40, reason: 300, shiftName: 60 } as const;

/** The parent choice meaning "at the top of the structure" (a parentId of null). */
export const TOP = 'top';

const fewer = (n: number) => `Must be ${n} characters or fewer.`;

export interface UnitValues {
  name: string;
  code: string;
  /** OrgUnitKind as the select's key: "0" a unit, "1" a division. */
  kind: string;
  typeLabel: string;
  /** A unit's id, or TOP. */
  parent: string;
}

const unitSchema = z.object({
  name: z.string().trim().min(1, 'Enter a name.').max(limits.unitName, fewer(limits.unitName)),
  code: z.string().trim().max(limits.unitCode, fewer(limits.unitCode)),
  typeLabel: z.string().trim().max(limits.typeLabel, fewer(limits.typeLabel)),
  kind: z.enum(['0', '1'], { error: 'Choose a unit or a division.' }),
});

export type FieldErrors<K extends string> = Partial<Record<K, string>>;

function issuesOf<K extends string>(result: z.ZodSafeParseResult<unknown>): FieldErrors<K> {
  const errors: FieldErrors<K> = {};
  if (result.success) return errors;
  for (const issue of result.error.issues) {
    const key = String(issue.path[0]) as K;
    errors[key] ??= issue.message;
  }
  return errors;
}

export const checkUnit = (v: UnitValues) => issuesOf<keyof UnitValues>(unitSchema.safeParse(v));

/** A unit's values for the dialog: as the list read it. */
export function unitValues(unit: OrgUnit | undefined, parent?: string): UnitValues {
  return {
    name: unit?.name ?? '',
    code: unit?.code ?? '',
    kind: String(unit?.kind ?? 0),
    typeLabel: unit?.typeLabel ?? '',
    parent: unit ? (unit.parentId ?? TOP) : (parent ?? TOP),
  };
}

const orNull = (s: string) => s.trim() || null;
const parentOf = (v: UnitValues) => (v.parent === TOP ? null : v.parent);

export function toCreateUnit(v: UnitValues): CreateUnitRequest {
  return { name: v.name.trim(), code: orNull(v.code), kind: Number(v.kind), typeLabel: orNull(v.typeLabel), parentId: parentOf(v) };
}

/** Every field (a save replaces them all) and the version the edit began with (`expectedVersion`). */
export function toUpdateUnit(v: UnitValues, unit: OrgUnit): Unconfirmed<UpdateUnitRequest> {
  return { ...toCreateUnit(v), expectedVersion: unit.version };
}

/** The categories a unit's records can carry from their creation (RestrictionCategories; Juvenile and Sealed cannot). */
export const restrictionCategories = ['Sensitive', 'Internal'] as const;
export type RestrictionCategory = (typeof restrictionCategories)[number];

export interface RestrictionValues {
  /** A category, or "" to clear it. */
  category: string;
  reason: string;
}

const restrictionSchema = z.object({
  category: z.union([z.literal(''), z.enum(restrictionCategories)]),
  // Clearing opens the unit's new records as setting closes them: a reason either way.
  reason: z.string().trim().min(1, 'Give the reason.').max(limits.reason, fewer(limits.reason)),
});

export const checkRestriction = (v: RestrictionValues) => issuesOf<keyof RestrictionValues>(restrictionSchema.safeParse(v));

export function toDefaultRestriction(v: RestrictionValues): SetDefaultRestrictionRequest {
  return { category: v.category || null, reason: v.reason.trim() };
}

export interface ShiftValues {
  name: string;
  startsAt: string;
  endsAt: string;
}

// H:mm or HH:mm on the 24-hour clock, as the route reads it (OrganizationApiEndpoints.TimeFormats).
const timeOfDay = /^([01]?\d|2[0-3]):([0-5]\d)$/;
const time = z.string().trim().regex(timeOfDay, 'Enter a time as HH:mm, 00:00 to 23:59.');

const shiftSchema = z
  .object({ name: z.string().trim().min(1, 'Enter a name.').max(limits.shiftName, fewer(limits.shiftName)), startsAt: time, endsAt: time })
  .refine((v) => minutes(v.startsAt) !== minutes(v.endsAt), {
    path: ['endsAt'],
    message: 'A shift ends at a different time than it starts.',
  });

export const checkShift = (v: ShiftValues) => issuesOf<keyof ShiftValues>(shiftSchema.safeParse(v));

function minutes(value: string): number | undefined {
  const m = timeOfDay.exec(value.trim());
  return m ? Number(m[1]) * 60 + Number(m[2]) : undefined;
}

/** "07:00" from what the API writes for a time of day ("07:00:00", "7:00"), or the text as it came. */
export function hhmm(value: string): string {
  const m = /^(\d{1,2}):(\d{2})/.exec(value.trim());
  return m ? `${(m[1] ?? '').padStart(2, '0')}:${m[2]}` : value;
}

/** Whether a shift from these times ends the next day (Shift.CrossesMidnight): its end is before its start. */
export function crossesMidnight(startsAt: string, endsAt: string): boolean {
  const start = minutes(startsAt);
  const end = minutes(endsAt);
  return start !== undefined && end !== undefined && end < start;
}

export function shiftValues(shift: Shift | undefined): ShiftValues {
  return { name: shift?.name ?? '', startsAt: shift ? hhmm(shift.startsAt) : '', endsAt: shift ? hhmm(shift.endsAt) : '' };
}

export function toCreateShift(v: ShiftValues): CreateShiftRequest {
  return { name: v.name.trim(), startsAt: hhmm(v.startsAt), endsAt: hhmm(v.endsAt) };
}

export function toUpdateShift(v: ShiftValues, shift: Shift): UpdateShiftRequest {
  return { ...toCreateShift(v), expectedVersion: shift.version };
}

/**
 * A 400 `validation`'s messages by field, through a map from the server's property names (the validator's, or the
 * route's own lower-case ones such as `startsAt`) to the form's fields, compared without case. What maps to no field is
 * returned under `other`, to show in the dialog: nothing the server says is dropped. Undefined for any other problem.
 */
export function serverErrors<K extends string>(
  problem: unknown,
  fields: Record<string, K>,
): { fields: FieldErrors<K>; other: string[] } | undefined {
  if (!(problem instanceof ApiProblem) || problem.problem.code !== ProblemCodes.validation) return undefined;
  // A validation refusal naming no field is shown whole, as any other problem.
  if (!Object.values(problem.problem.errors ?? {}).some((m) => m.length > 0)) return undefined;
  const byName = new Map(Object.entries(fields).map(([server, field]) => [server.toLowerCase(), field]));
  const found: FieldErrors<K> = {};
  const other: string[] = [];
  for (const [name, messages] of Object.entries(problem.problem.errors ?? {})) {
    const field = byName.get(name.toLowerCase());
    const message = messages[0];
    if (!message) continue;
    if (field && !found[field]) found[field] = message;
    else other.push(message);
  }
  return { fields: found, other };
}
