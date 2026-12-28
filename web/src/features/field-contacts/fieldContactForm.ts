// The entry form of a field contact (roadmap 1.17, PR 8a): its values, the rules that need no server (each names what it
// mirrors), and the request body, typed from the contract. The server is the authority: FieldContactDetailsValidator and
// the domain refuse what this lets through, and their 400 lands on the fields (serverField). What a contact still needs
// before it is submitted (a legal basis, a search's basis, a stop's answers) is the server's `missing`, not repeated here:
// a draft may be saved without it.
import { z } from 'zod';
import type { AgencySettings } from '../../api/agency';
import { resolveLocal, toLocalInput, utcInstant } from '../../time/zonedTime';
import { instantIso, localValue, nowValues } from '../incidents/incidentForm';
import { fromRecord, toOfficersRequest, type StagedOfficer } from '../incidents/officers';
import type { FieldContact, FieldContactKind, FieldContactOptions, FieldContactRequest, FieldContactRole } from './api';
import { personText } from './labels';

/** FieldContactValues.cs and FieldContact.cs: lengths and counts. */
export const limits = {
  locationDetail: 200,
  legalBasis: 2000,
  narrative: 4000,
  description: 2000,
  reason: 500,
  /** Typed, with spaces and dashes; the plate itself is at most ten letters and digits. */
  plateTyped: 20,
  persons: 50,
  vehicles: 20,
  actions: 20,
  /** PersonAge.Maximum. */
  age: 120,
} as const;

type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>;

const max = (n: number) => `Must be ${n.toLocaleString('en-US')} characters or fewer.`;
const text = (n: number) => z.string().max(n, max(n));
const age = z
  .string()
  .trim()
  .refine((v) => v === '' || (/^\d{1,3}$/.test(v) && Number(v) <= limits.age), `Enter an age from 0 to ${limits.age}.`);

const vehicle = z.object({
  /** The line on this form, which a person's `vehicleKey` names. */
  key: z.string(),
  lineId: z.string().nullable(),
  vehicleId: z.string().nullable(),
  /** The vehicle record in words; never sent. */
  label: z.string(),
  /** Its record is one the reader may not see: kept by its line alone. */
  hidden: z.boolean(),
  /** It leads back to a victim whose name the user may not see (1.27): kept, with its plate, by its line alone. */
  vehicleWithheld: z.boolean(),
  plateNumber: text(limits.plateTyped),
  plateStateCode: z.string(),
  description: text(limits.description),
  descriptionWithheld: z.boolean(),
});
export type VehicleLine = z.infer<typeof vehicle>;

const person = z.object({
  lineId: z.string().nullable(),
  nameId: z.string().nullable(),
  /** Who the line names; never sent. */
  label: z.string(),
  /** Nobody is named on the line: it needs a description. */
  unidentified: z.boolean(),
  hidden: z.boolean(),
  nameWithheld: z.boolean(),
  /** The person's date of birth is on their record, so no age is estimated. */
  bornKnown: z.boolean(),
  role: z.string().min(1, 'Choose the person’s part.'),
  estimatedAgeLow: age,
  estimatedAgeHigh: age,
  descriptionAtTime: text(limits.description),
  descriptionWithheld: z.boolean(),
  vehicleKey: z.string(),
});
export type PersonLine = z.infer<typeof person>;

const action = z.object({
  actionId: z.string(),
  basis: text(limits.legalBasis),
  basisWithheld: z.boolean(),
});
export type ActionLine = z.infer<typeof action>;

const choice = z.enum(['earlier', 'later']).optional();

const shape = z.object({
  kind: z.string().min(1, 'Choose the kind of contact.'),
  reasonId: z.string(),
  contactedAt: z.string(),
  contactedAtChoice: choice,
  endedAt: z.string(),
  endedAtChoice: choice,
  locationId: z.string().nullable(),
  locationDetail: text(limits.locationDetail),
  legalBasis: text(limits.legalBasis),
  narrative: text(limits.narrative),
  vehicles: z.array(vehicle).max(limits.vehicles, `A contact has at most ${limits.vehicles} vehicles.`),
  persons: z.array(person).max(limits.persons, `A contact has at most ${limits.persons} people.`),
  actions: z.array(action).max(limits.actions, `A contact has at most ${limits.actions} actions.`),
});
export type FieldContactValues = z.infer<typeof shape>;

export interface FormContext {
  /** The zone its times are shown and typed in: the contact's own, or the agency's for a new one. */
  zone: string;
  modes: TimeModes;
  /** The state asks its own reason for a stop, so the contact's is not asked there (A7). */
  stopHasOwnReason: boolean;
  /** Where it was is not shown to this reader, so nothing says it is missing. */
  locationHidden: boolean;
}

/** The reason is asked: of every contact but a stop whose state asks its own (FieldContact.EnsureReason, A7). */
export const asksReason = (kind: string, ctx: Pick<FormContext, 'stopHasOwnReason'>) =>
  !(kind === 'MotorVehicleStop' && ctx.stopHasOwnReason);

export const fieldContactSchema = (ctx: FormContext) =>
  shape.superRefine((v, z) => {
    const issue = (path: (string | number)[], message: string) => z.addIssue({ code: 'custom', path, message });

    // The kind first: until it is chosen the reason is not on the form.
    if (!v.reasonId && v.kind && v.kind !== 'MotorVehicleStop')
      issue(['reasonId'], 'Choose the reason for the contact.');

    // The times: typed on the contact's clock; a time the clocks skip or repeat follows the agency's settings.
    for (const [field, label] of [
      ['contactedAt', 'when it began'],
      ['endedAt', 'when it ended'],
    ] as const) {
      const local = v[field];
      if (!local) {
        if (field === 'contactedAt') issue([field], 'Enter the date and time it began.');
        continue;
      }
      const r = resolveLocal(local, ctx.zone);
      if (!r) issue([field], `Enter the date and time ${label}.`);
      else if (r.kind === 'nonexistent' && ctx.modes.nonexistentLocalTime === 'Reject')
        issue(
          [field],
          `That time does not exist in ${ctx.zone}: the clocks went forward. Did you mean ${toLocalInput(r.shifted.instant, ctx.zone).replace('T', ' ')}?`,
        );
      else if (r.kind === 'ambiguous' && ctx.modes.ambiguousLocalTime === 'Ask' && !v[`${field}Choice`])
        issue([`${field}Choice`], 'Choose which of the two times you mean.');
    }
    const at = (local: string, c: 'earlier' | 'later' | undefined) => {
      const iso = instantIso(local, c, ctx.zone, ctx.modes);
      return iso === null ? null : utcInstant(iso);
    };
    const began = at(v.contactedAt, v.contactedAtChoice);
    const ended = at(v.endedAt, v.endedAtChoice);
    // This device's clock may run behind the server's: five minutes are left to the server.
    const now = Date.now() + 5 * 60_000;
    if (began !== null && began > now) issue(['contactedAt'], 'The contact cannot be in the future.');
    if (ended !== null && began !== null && ended < began) issue(['endedAt'], 'It cannot end before it began.');
    else if (ended !== null && ended > now) issue(['endedAt'], 'It cannot end in the future.');

    if (!v.locationId && !ctx.locationHidden) issue(['locationId'], 'Choose the location of the contact.');

    if (v.persons.length === 0 && v.vehicles.length === 0)
      issue(['persons'], 'Name at least one person or one vehicle.');
    v.persons.forEach((p, i) => {
      if (p.unidentified && !p.descriptionAtTime.trim() && !p.descriptionWithheld)
        issue(['persons', i, 'descriptionAtTime'], 'Describe a person who was not identified.');
      if (p.estimatedAgeLow && p.estimatedAgeHigh && Number(p.estimatedAgeLow) > Number(p.estimatedAgeHigh))
        issue(['persons', i, 'estimatedAgeHigh'], 'The oldest age cannot be below the youngest.');
      if (p.nameId && v.persons.findIndex((q) => q.nameId === p.nameId) < i)
        issue(['persons', i, 'role'], 'This person is on the contact already.');
    });
    v.vehicles.forEach((c, i) => {
      if (!c.vehicleId && !c.hidden && !c.vehicleWithheld && !c.plateNumber.trim() && !c.description.trim())
        issue(['vehicles', i, 'plateNumber'], 'Give the plate, or describe the vehicle.');
      if (c.plateNumber.replace(/[^A-Za-z0-9]/g, '').length > 10)
        issue(['vehicles', i, 'plateNumber'], 'A plate has at most 10 letters and digits.');
      if (c.vehicleId && v.vehicles.findIndex((d) => d.vehicleId === c.vehicleId) < i)
        issue(['vehicles', i, 'plateNumber'], 'This vehicle is on the contact already.');
      const state = c.plateStateCode.trim();
      if (state && !/^[A-Za-z]{2}$/.test(state)) issue(['vehicles', i, 'plateStateCode'], 'Use the two-letter code.');
    });
  });

let made = 0;
/** A line's key on this form; nothing outside the form sees it. */
export const newKey = () => `new-${(made += 1)}`;

export const emptyVehicle = (stateCode: string): VehicleLine => ({
  key: newKey(),
  lineId: null,
  vehicleId: null,
  label: '',
  hidden: false,
  vehicleWithheld: false,
  plateNumber: '',
  plateStateCode: stateCode,
  description: '',
  descriptionWithheld: false,
});

export const emptyPerson = (role: string): PersonLine => ({
  lineId: null,
  nameId: null,
  label: 'Unidentified',
  unidentified: true,
  hidden: false,
  nameWithheld: false,
  bornKnown: false,
  role,
  estimatedAgeLow: '',
  estimatedAgeHigh: '',
  descriptionAtTime: '',
  descriptionWithheld: false,
  vehicleKey: '',
});

/**
 * The part a person added now most likely had: on a stop the first is its driver and the rest passengers; elsewhere the
 * first is who the contact was with and the rest were with them. The officer can change it.
 */
export function nextRole(kind: string, persons: readonly Pick<PersonLine, 'role'>[]): FieldContactRole {
  if (kind === 'MotorVehicleStop') return persons.some((p) => p.role === 'Driver') ? 'Passenger' : 'Driver';
  return persons.length === 0 ? 'Contacted' : 'Companion';
}

/** A new contact's form: it began now, on the agency's clock, and in an hour the clocks repeat in the one it is. */
export function emptyContact(zone: string, now = Date.now()): FieldContactValues {
  const began = nowValues(zone, now);
  return {
    kind: '',
    reasonId: '',
    contactedAt: began.reportedOn,
    endedAt: '',
    contactedAtChoice: began.reportedOnChoice,
    endedAtChoice: undefined,
    locationId: null,
    locationDetail: '',
    legalBasis: '',
    narrative: '',
    vehicles: [],
    persons: [],
    actions: [],
  };
}

/** What `vehicleLabel` says of a vehicle seen and not in the index. */
export const noVehicleWords = 'Vehicle';

/** "2019 Ford F-150": what the contact's own copy says of a vehicle. */
export function vehicleLabel(v: FieldContact['vehicles'][number]): string {
  const s = v.snapshot;
  const words = s ? [s.modelYear, s.make, s.model].filter(Boolean).join(' ') : '';
  if (words) return words;
  if (v.vehicleWithheld) return 'A vehicle withheld from you';
  if (v.vehicleHidden) return 'A vehicle whose record you may not see';
  return s?.sourceRecordNumber
    ? `Vehicle #${s.sourceRecordNumber}`
    : v.vehicleId
      ? 'A vehicle of the index'
      : noVehicleWords;
}

/** A vehicle as the contact shows it: what it is, and its plate. One known by its plate or description only is told by those. */
export function vehicleWords(v: FieldContact['vehicles'][number]): { label?: string; plate?: string } {
  const label = vehicleLabel(v);
  return {
    ...(label !== noVehicleWords || (!v.plateNumber && !v.description) ? { label } : {}),
    ...(v.plateNumber ? { plate: [v.plateNumber, v.plateStateCode].filter(Boolean).join(' ') } : {}),
  };
}

/** The form as the contact stands. */
export function contactValues(c: FieldContact): FieldContactValues {
  const began = localValue(c.contactedAt, c.timeZoneId);
  const ended = localValue(c.endedAt, c.timeZoneId);
  return {
    kind: c.kind,
    reasonId: c.reasonId ?? '',
    contactedAt: began.local,
    contactedAtChoice: began.choice,
    endedAt: ended.local,
    endedAtChoice: ended.choice,
    locationId: c.locationId ?? null,
    locationDetail: c.locationDetail ?? '',
    legalBasis: c.legalBasis ?? '',
    narrative: c.narrative ?? '',
    vehicles: c.vehicles.map((v) => ({
      key: v.lineId,
      lineId: v.lineId,
      vehicleId: v.vehicleId ?? null,
      label: vehicleLabel(v),
      hidden: v.vehicleHidden ?? false,
      vehicleWithheld: v.vehicleWithheld ?? false,
      plateNumber: v.plateNumber ?? '',
      plateStateCode: v.plateStateCode ?? '',
      description: v.description ?? '',
      descriptionWithheld: v.descriptionWithheld ?? false,
    })),
    persons: c.persons.map((p) => ({
      lineId: p.lineId,
      nameId: p.nameId ?? null,
      label: personText(p),
      unidentified: !p.nameId && !p.nameHidden && !p.nameWithheld && !p.snapshot,
      hidden: p.nameHidden ?? false,
      nameWithheld: p.nameWithheld ?? false,
      bornKnown: Boolean(p.snapshot?.dateOfBirth),
      role: p.role,
      estimatedAgeLow: p.estimatedAgeLow == null ? '' : String(p.estimatedAgeLow),
      estimatedAgeHigh: p.estimatedAgeHigh == null ? '' : String(p.estimatedAgeHigh),
      descriptionAtTime: p.descriptionAtTime ?? '',
      descriptionWithheld: p.descriptionWithheld ?? false,
      vehicleKey: p.vehicleNumber == null ? '' : (c.vehicles[p.vehicleNumber - 1]?.lineId ?? ''),
    })),
    actions: c.actions.map((a) => ({
      actionId: a.actionId,
      basis: a.basis ?? '',
      basisWithheld: a.basisWithheld ?? false,
    })),
  };
}

const blank = (v: string) => (v.trim() === '' ? null : v.trim());
const number = (v: string) => (v.trim() === '' ? null : Number(v));

/**
 * The contact as the API takes it, whole: a save replaces every field. A time nobody touched goes back exactly as it was
 * read, and `officers` only when they changed (null leaves them as they are).
 */
export function toDetails(
  v: FieldContactValues,
  ctx: FormContext,
  { stored, officers }: { stored?: FieldContact | undefined; officers?: readonly StagedOfficer[] | null } = {},
): FieldContactRequest {
  const was = stored ? contactValues(stored) : undefined;
  const time = (field: 'contactedAt' | 'endedAt') => {
    const c = `${field}Choice` as const;
    if (stored && was && v[field] === was[field] && v[c] === was[c]) return stored[field] ?? null;
    return instantIso(v[field], v[c], ctx.zone, ctx.modes);
  };
  return {
    kind: v.kind as FieldContactKind,
    // A reason chosen before the contact was made a stop is no longer on the form; one a stop was recorded with stays.
    reasonId: asksReason(v.kind, ctx) || stored?.kind === v.kind ? blank(v.reasonId) : null,
    contactedAt: time('contactedAt'),
    endedAt: time('endedAt'),
    locationId: v.locationId,
    locationDetail: blank(v.locationDetail),
    legalBasis: blank(v.legalBasis),
    narrative: blank(v.narrative),
    persons: v.persons.map((p) => {
      const inVehicle = v.vehicles.findIndex((c) => c.key === p.vehicleKey);
      return {
        lineId: p.lineId,
        nameId: p.nameId,
        role: p.role as FieldContactRole,
        estimatedAgeLow: p.bornKnown ? null : number(p.estimatedAgeLow),
        estimatedAgeHigh: p.bornKnown ? null : number(p.estimatedAgeHigh),
        descriptionAtTime: blank(p.descriptionAtTime),
        vehicleNumber: inVehicle < 0 ? null : inVehicle + 1,
      };
    }),
    vehicles: v.vehicles.map((c) => ({
      lineId: c.lineId,
      vehicleId: c.vehicleId,
      plateNumber: blank(c.plateNumber),
      // A state without a plate says nothing (FieldContactVehicleLine): the default is not sent alone.
      plateStateCode: blank(c.plateNumber) ? (blank(c.plateStateCode)?.toUpperCase() ?? null) : null,
      vehicleWithheld: c.vehicleWithheld,
      description: blank(c.description),
    })),
    actions: v.actions.map((a) => ({ actionId: a.actionId, basis: blank(a.basis) })),
    officers: officers ? toOfficersRequest(officers) : null,
  };
}

export const officersOf = (c: FieldContact) => fromRecord(c.officers);

/** The actions a form offers: the agency's, and any on the contact the agency has since retired. */
export function offeredActions(options: FieldContactOptions, stored?: FieldContact) {
  const known = new Set(options.actions.map((a) => a.id));
  return [
    ...options.actions.map((a) => ({ id: a.id, label: a.label, needsBasis: a.needsBasis })),
    ...(stored?.actions ?? [])
      .filter((a) => !known.has(a.actionId))
      .map((a) => ({ id: a.actionId, label: a.label, needsBasis: Boolean(a.basis) || Boolean(a.basisWithheld) })),
  ];
}

const direct: Record<string, string> = {
  Kind: 'kind',
  ReasonId: 'reasonId',
  ContactedAt: 'contactedAt',
  EndedAt: 'endedAt',
  LocationId: 'locationId',
  LocationDetail: 'locationDetail',
  LegalBasis: 'legalBasis',
  Narrative: 'narrative',
  Persons: 'persons',
  Vehicles: 'vehicles',
  Actions: 'actions',
};
const lineFields: Record<string, string> = {
  Role: 'role',
  NameId: 'role',
  LineId: 'role',
  EstimatedAgeLow: 'estimatedAgeLow',
  EstimatedAgeHigh: 'estimatedAgeHigh',
  DescriptionAtTime: 'descriptionAtTime',
  VehicleNumber: 'vehicleKey',
  VehicleId: 'plateNumber',
  PlateNumber: 'plateNumber',
  PlateStateCode: 'plateStateCode',
  Description: 'description',
  Basis: 'basis',
  ActionId: 'basis',
};

/** Where a server validation error lands: `Details.Persons[1].NameId` on the second person; the rest in the summary. */
export function serverField(serverName: string): string | undefined {
  const name = serverName.replace(/^(Input\.|Details\.)+/i, '');
  if (direct[name]) return direct[name];
  const line = /^(Persons|Vehicles|Actions)\[(\d+)\](?:\.(\w+))?$/.exec(name);
  if (!line) return undefined;
  const list = (line[1] ?? '').toLowerCase();
  const first = { persons: 'role', vehicles: 'plateNumber', actions: 'basis' }[list] ?? 'role';
  const field = list === 'vehicles' && line[3] === 'LineId' ? first : (lineFields[line[3] ?? ''] ?? first);
  return `${list}.${line[2]}.${field}`;
}

const lineWords: Record<string, string> = {
  role: 'part',
  estimatedAgeLow: 'youngest age',
  estimatedAgeHigh: 'oldest age',
  descriptionAtTime: 'description',
  vehicleKey: 'vehicle',
  plateNumber: 'plate',
  plateStateCode: 'plate state',
  description: 'description',
  basis: 'basis',
};

/** The lines' errors as summary entries, each a link to its field ("Person 2, description"). */
export function lineErrors(errors: { persons?: unknown; vehicles?: unknown; actions?: unknown }): {
  errors: Record<string, { message: string }>;
  labels: Record<string, string>;
} {
  const out = { errors: {} as Record<string, { message: string }>, labels: {} as Record<string, string> };
  for (const [list, word] of [
    ['persons', 'Person'],
    ['vehicles', 'Vehicle'],
    ['actions', 'Action'],
  ] as const) {
    const lines = errors[list];
    // A list's own error, which React Hook Form keeps on its root.
    const own = (lines as { root?: { message?: string } } | undefined)?.root?.message;
    if (own) out.errors[list] = { message: own };
    if (!Array.isArray(lines)) continue;
    lines.forEach((line: unknown, i) => {
      if (!line || typeof line !== 'object') return;
      for (const [field, e] of Object.entries(line as Record<string, { message?: string } | undefined>)) {
        if (!e?.message) continue;
        const name = `${list}.${i}.${field}`;
        out.errors[name] = { message: e.message };
        out.labels[name] = `${word} ${i + 1}, ${lineWords[field] ?? field}`;
      }
    });
  }
  return out;
}

export const contactLabels: Record<string, string> = {
  kind: 'Kind of contact',
  reasonId: 'Reason',
  contactedAt: 'Began',
  contactedAtChoice: 'Began: which of the two times',
  endedAt: 'Ended',
  endedAtChoice: 'Ended: which of the two times',
  locationId: 'Location',
  locationDetail: 'Where exactly',
  legalBasis: 'Legal basis',
  narrative: 'Narrative',
  persons: 'People',
  vehicles: 'Vehicles',
  actions: 'Actions taken',
};
