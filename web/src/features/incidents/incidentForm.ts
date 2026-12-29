// The incident editor's form: what can be checked without the server, and how its values become the API's
// UpdateIncidentRequest. The server stays the authority; each rule names what it mirrors.
import { z } from 'zod';
import type { AgencySettings } from '../../api/agency';
import { resolveLocal, toLocalInput, toOffsetIso, utcInstant } from '../../time/zonedTime';
import type { Incident, UpdateIncidentRequest } from './api';

export const occurredOnChoices = [
  { id: 'earlier', label: 'The first one (daylight time)' },
  { id: 'later', label: 'The second one (standard time)' },
];

type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'> | undefined;
type Choice = 'earlier' | 'later' | undefined;

/**
 * The incident's times (post-MVP item 2, "When it happened"): when it occurred from (the stored `occurredOn`, which NIBRS
 * DE 3 reads), occurred to (the end of a span), and when it was reported. Each is typed on the agency's clock with its
 * answer for a time the clocks repeat.
 */
export const timeFields = ['occurredOn', 'occurredTo', 'reportedOn'] as const;
export type TimeField = (typeof timeFields)[number];
export const choiceFields = {
  occurredOn: 'occurredOnChoice',
  occurredTo: 'occurredToChoice',
  reportedOn: 'reportedOnChoice',
} as const satisfies Record<TimeField, string>;
type ChoiceField = (typeof choiceFields)[TimeField];
export type TimeValues = { [F in TimeField]: string } & { [C in ChoiceField]?: Choice };

/** The order the server keeps (SaveIncidentPageCommandValidator, Incident.EnsureTimesInOrder), worded as it words it. */
export const timeOrderMessages = {
  toNeedsStart: 'Enter when it occurred from before when it occurred to.',
  toBeforeStart: "Occurred to can't be before occurred from.",
  reportedBeforeStart: "Reported on can't be before occurred from.",
  toInFuture: "Occurred to can't be in the future.",
  reportedInFuture: "Reported on can't be in the future.",
} as const;

/** The same, on a page that names the two occurred times in its own words (entry by type: "Last seen fine", "Found"). */
const orderMessagesOf = (names: Record<'occurredOn' | 'occurredTo', string> | undefined) =>
  names
    ? {
        toNeedsStart: `Enter “${names.occurredOn}” before “${names.occurredTo}”.`,
        toBeforeStart: `“${names.occurredTo}” can't be before “${names.occurredOn}”.`,
        reportedBeforeStart: `Reported on can't be before “${names.occurredOn}”.`,
        toInFuture: `“${names.occurredTo}” can't be in the future.`,
        reportedInFuture: timeOrderMessages.reportedInFuture,
      }
    : timeOrderMessages;

/**
 * The lengths the server allows (IncidentDetailsValidator): the incident number to its column, since the agency's
 * numbering format may make it long (IncidentDetails.MaxIncidentNumLength); the CFS and local numbers to 30
 * (IncidentDetails.MaxNumberLength); the description to 500 on create (CreateIncidentCommandValidator) and to the
 * domain's limit on a save (IncidentDetails.MaxDescriptionLength).
 */
export const incidentLimits = {
  incidentNum: 450,
  number: 30,
  createDescription: 500,
  description: 50_000,
} as const;

const tooLong = (n: number) => `Must be ${n.toLocaleString('en-US')} characters or fewer.`;

// IncidentDetails.razor marks the incident number required on a save. On create it may be blank: CreateIncidentHandler
// then takes the agency's next number (`mode: 'create'`).
export const incidentFormSchema = (
  zone: string,
  modes: TimeModes,
  {
    mode = 'save',
    whenLabels,
  }: { mode?: 'create' | 'save'; whenLabels?: Record<'occurredOn' | 'occurredTo', string> | undefined } = {},
) =>
  z
    .object({
      incidentNum:
        mode === 'save'
          ? z
              .string()
              .trim()
              .min(1, 'Enter the incident number.')
              .max(incidentLimits.incidentNum, tooLong(incidentLimits.incidentNum))
          : z.string().trim().max(incidentLimits.incidentNum, tooLong(incidentLimits.incidentNum)),
      cfsNum: z.string().max(incidentLimits.number, tooLong(incidentLimits.number)),
      localNum: z.string().max(incidentLimits.number, tooLong(incidentLimits.number)),
      description:
        mode === 'save'
          ? z.string().max(incidentLimits.description, tooLong(incidentLimits.description))
          : z.string().max(incidentLimits.createDescription, tooLong(incidentLimits.createDescription)),
      occurredOn: z.string(),
      occurredOnChoice: z.enum(['earlier', 'later']).optional(),
      occurredTo: z.string(),
      occurredToChoice: z.enum(['earlier', 'later']).optional(),
      reportedOn: z.string(),
      reportedOnChoice: z.enum(['earlier', 'later']).optional(),
      /** The chosen location record, or null for none. */
      locationId: z.string().nullable(),
    })
    .superRefine((v, ctx) => {
      for (const field of timeFields) {
        const choice = choiceFields[field];
        const local = v[field];
        if (!local) continue;
        const r = resolveLocal(local, zone);
        if (!r) {
          ctx.addIssue({ code: 'custom', path: [field], message: 'Enter a date and time.' });
        } else if (r.kind === 'nonexistent' && (modes?.nonexistentLocalTime ?? 'Reject') === 'Reject') {
          ctx.addIssue({
            code: 'custom',
            path: [field],
            message: `That time does not exist in ${zone}: the clocks went forward. Did you mean ${toLocalInput(r.shifted.instant, zone).replace('T', ' ')}?`,
          });
        } else if (r.kind === 'ambiguous' && (modes?.ambiguousLocalTime ?? 'Ask') === 'Ask' && !v[choice]) {
          ctx.addIssue({
            code: 'custom',
            path: [choice],
            message: 'Choose which of the two times you mean.',
          });
        }
      }

      // The order the server refuses to break, compared as instants at the minute the form holds.
      const from = instantOf(v.occurredOn, v.occurredOnChoice, zone, modes);
      const to = instantOf(v.occurredTo, v.occurredToChoice, zone, modes);
      const reported = instantOf(v.reportedOn, v.reportedOnChoice, zone, modes);
      // The server refuses a time after its own clock; this device's may be behind it, and a stored Reported on is the
      // server's minute, so the screen allows five minutes and leaves anything nearer to the server.
      const now = Date.now() + 5 * 60_000;
      const issue = (path: TimeField, message: string) => ctx.addIssue({ code: 'custom', path: [path], message });
      const says = orderMessagesOf(whenLabels);
      if (v.occurredTo && !v.occurredOn) issue('occurredTo', says.toNeedsStart);
      else if (from !== null && to !== null && to < from) issue('occurredTo', says.toBeforeStart);
      else if (to !== null && to > now) issue('occurredTo', says.toInFuture);
      if (from !== null && reported !== null && reported < from) issue('reportedOn', says.reportedBeforeStart);
      else if (reported !== null && reported > now) issue('reportedOn', says.reportedInFuture);
    });

export type IncidentFormValues = z.infer<ReturnType<typeof incidentFormSchema>>;

/** The instant (ms) a typed time means, per the agency's clock-change settings; null when it is blank or half typed. */
function instantOf(local: string, choice: Choice, zone: string, modes: TimeModes): number | null {
  const iso = instantIso(local, choice, zone, modes);
  return iso === null ? null : utcInstant(iso);
}

/** The instant a typed time means, with its offset, per the agency's clock-change settings. */
export function instantIso(local: string, choice: Choice, zone: string, modes: TimeModes): string | null {
  if (!local) return null;
  const r = resolveLocal(local, zone);
  if (!r) return null;
  if (r.kind === 'exact') return toOffsetIso(r.instant, r.offset);
  if (r.kind === 'nonexistent') return toOffsetIso(r.shifted.instant, r.shifted.offset);
  const pick = choice ?? (modes?.ambiguousLocalTime === 'AssumeStandard' ? 'later' : 'earlier');
  const chosen = pick === 'later' ? r.later : r.earlier;
  return toOffsetIso(chosen.instant, chosen.offset);
}

/** The instant the form's occurred-on means, with its offset, per the agency's clock-change settings. */
export function occurredOnIso(values: IncidentFormValues, zone: string, modes: TimeModes): string | null {
  return instantIso(values.occurredOn, values.occurredOnChoice, zone, modes);
}

/**
 * The form's value for a stored instant: the wall time in the zone and, for a time in a repeated hour, which of the two
 * it is, so opening and saving a record never moves it.
 */
export function localValue(stored: string | null | undefined, zone: string): { local: string; choice: Choice } {
  if (!stored) return { local: '', choice: undefined };
  const instant = utcInstant(stored);
  const local = toLocalInput(instant, zone);
  const r = resolveLocal(local, zone);
  const minute = Math.floor(instant / 60_000) * 60_000;
  return { local, choice: r?.kind === 'ambiguous' ? (r.later.instant === minute ? 'later' : 'earlier') : undefined };
}

/** The form's three times for the stored ones (see `localValue`). */
export function timeValues(incident: Incident, zone: string): TimeValues {
  const on = localValue(incident.occurredOn, zone);
  const to = localValue(incident.occurredTo, zone);
  const reported = localValue(incident.reportedOn, zone);
  return {
    occurredOn: on.local,
    occurredOnChoice: on.choice,
    occurredTo: to.local,
    occurredToChoice: to.choice,
    reportedOn: reported.local,
    reportedOnChoice: reported.choice,
  };
}

/** The form's occurred-on for a stored instant (see `timeValues`). */
export function occurredOnValues(
  incident: Incident,
  zone: string,
): Pick<IncidentFormValues, 'occurredOn' | 'occurredOnChoice'> {
  const { occurredOn, occurredOnChoice } = timeValues(incident, zone);
  return { occurredOn, occurredOnChoice };
}

/** Now, on the zone's clock, to the minute: the value a new report's Reported on starts with. */
export function nowLocal(zone: string, now = Date.now()): string {
  return toLocalInput(Math.floor(now / 60_000) * 60_000, zone);
}

/**
 * Now as a new report's Reported on: the minute on the zone's clock and, in an hour the clocks repeat, which of the two
 * it is, so the officer is never asked about a time they did not type.
 */
export function nowValues(zone: string, now = Date.now()): { reportedOn: string; reportedOnChoice: Choice } {
  const { local, choice } = localValue(new Date(Math.floor(now / 60_000) * 60_000).toISOString(), zone);
  return { reportedOn: local, reportedOnChoice: choice };
}

/**
 * What a save sends: the fields the user edited (React Hook Form's dirty fields) as typed, every other field as the
 * newest read of the record has it (`latest`). Without this, a field another user changed while this user's lock had
 * lapsed with edits on screen would be sent back as this screen first loaded it, silently reverting their change.
 * The editor also refreshes untouched fields from each newer read (`useRefreshFromRead` in components/formRefresh.ts);
 * this covers a save sent before that read lands. Occurred-on and which-occurrence go together.
 */
export function withLatest(
  values: IncidentFormValues,
  latest: IncidentFormValues,
  dirty: Partial<Record<keyof IncidentFormValues, unknown>>,
): IncidentFormValues {
  const edited = (k: keyof IncidentFormValues) => Boolean(dirty[k]);
  // Each time and its which-occurrence answer go together.
  const time = (f: TimeField) => edited(f) || edited(choiceFields[f]);
  const pick = (f: TimeField) => (time(f) ? values : latest);
  return {
    incidentNum: edited('incidentNum') ? values.incidentNum : latest.incidentNum,
    cfsNum: edited('cfsNum') ? values.cfsNum : latest.cfsNum,
    localNum: edited('localNum') ? values.localNum : latest.localNum,
    description: edited('description') ? values.description : latest.description,
    locationId: edited('locationId') ? values.locationId : latest.locationId,
    occurredOn: pick('occurredOn').occurredOn,
    occurredOnChoice: pick('occurredOn').occurredOnChoice,
    occurredTo: pick('occurredTo').occurredTo,
    occurredToChoice: pick('occurredTo').occurredToChoice,
    reportedOn: pick('reportedOn').reportedOn,
    reportedOnChoice: pick('reportedOn').reportedOnChoice,
  };
}

/** Charge links to add and remove with a save (staged on screen, as RecordChargesSection stages them). */
export interface ChargeChanges {
  add: string[];
  remove: string[];
}

export const noChargeChanges: ChargeChanges = { add: [], remove: [] };

/**
 * The PUT body. A save replaces every field (UpdateIncidentRequest), so what this screen does not edit is sent back
 * as the record has it, and a time the user did not touch exactly as stored (seconds included), in UTC. The span's end
 * and the report time go in `when`, which replaces both (post-MVP item 2).
 */
export function toUpdateRequest(
  values: IncidentFormValues,
  incident: Incident,
  zone: string,
  modes: TimeModes,
  loaded: TimeValues,
  charges: ChargeChanges = noChargeChanges,
): UpdateIncidentRequest {
  const send = (field: TimeField, stored: string | null | undefined) => {
    const choice = choiceFields[field];
    const unchanged = values[field] === loaded[field] && values[choice] === loaded[choice];
    return unchanged && stored
      ? new Date(utcInstant(stored)).toISOString()
      : instantIso(values[field], values[choice], zone, modes);
  };
  return {
    incidentNum: values.incidentNum.trim(),
    cfsNum: values.cfsNum,
    localNum: values.localNum,
    description: values.description,
    locationId: values.locationId,
    occurredOn: send('occurredOn', incident.occurredOn),
    occurredOnTimeZoneId: zone,
    chargeIdsToAdd: charges.add,
    chargeIdsToRemove: charges.remove,
    when: {
      occurredTo: send('occurredTo', incident.occurredTo),
      reportedOn: send('reportedOn', incident.reportedOn),
    },
  } satisfies UpdateIncidentRequest;
}
