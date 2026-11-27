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
  { mode = 'save' }: { mode?: 'create' | 'save' } = {},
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
      /** The chosen location record, or null for none. */
      locationId: z.string().nullable(),
    })
    .superRefine((v, ctx) => {
      if (!v.occurredOn) return;
      const r = resolveLocal(v.occurredOn, zone);
      if (!r) {
        ctx.addIssue({ code: 'custom', path: ['occurredOn'], message: 'Enter a date and time.' });
      } else if (r.kind === 'nonexistent' && (modes?.nonexistentLocalTime ?? 'Reject') === 'Reject') {
        ctx.addIssue({
          code: 'custom',
          path: ['occurredOn'],
          message: `That time does not exist in ${zone}: the clocks went forward. Did you mean ${toLocalInput(r.shifted.instant, zone).replace('T', ' ')}?`,
        });
      } else if (r.kind === 'ambiguous' && (modes?.ambiguousLocalTime ?? 'Ask') === 'Ask' && !v.occurredOnChoice) {
        ctx.addIssue({
          code: 'custom',
          path: ['occurredOnChoice'],
          message: 'Choose which of the two times you mean.',
        });
      }
    });

export type IncidentFormValues = z.infer<ReturnType<typeof incidentFormSchema>>;

/** The instant the form's occurred-on means, with its offset, per the agency's clock-change settings. */
export function occurredOnIso(values: IncidentFormValues, zone: string, modes: TimeModes): string | null {
  if (!values.occurredOn) return null;
  const r = resolveLocal(values.occurredOn, zone);
  if (!r) return null;
  if (r.kind === 'exact') return toOffsetIso(r.instant, r.offset);
  if (r.kind === 'nonexistent') return toOffsetIso(r.shifted.instant, r.shifted.offset);
  const pick = values.occurredOnChoice ?? (modes?.ambiguousLocalTime === 'AssumeStandard' ? 'later' : 'earlier');
  const chosen = pick === 'later' ? r.later : r.earlier;
  return toOffsetIso(chosen.instant, chosen.offset);
}

/**
 * The form's occurred-on for a stored instant: the wall time in the zone and, for a time in a repeated hour, which of
 * the two it is, so opening and saving a record never moves it.
 */
export function occurredOnValues(
  incident: Incident,
  zone: string,
): Pick<IncidentFormValues, 'occurredOn' | 'occurredOnChoice'> {
  if (!incident.occurredOn) return { occurredOn: '', occurredOnChoice: undefined };
  const instant = utcInstant(incident.occurredOn);
  const occurredOn = toLocalInput(instant, zone);
  const r = resolveLocal(occurredOn, zone);
  const minute = Math.floor(instant / 60_000) * 60_000;
  const occurredOnChoice = r?.kind === 'ambiguous' ? (r.later.instant === minute ? 'later' : 'earlier') : undefined;
  return { occurredOn, occurredOnChoice };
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
  const time = edited('occurredOn') || edited('occurredOnChoice');
  return {
    incidentNum: edited('incidentNum') ? values.incidentNum : latest.incidentNum,
    cfsNum: edited('cfsNum') ? values.cfsNum : latest.cfsNum,
    localNum: edited('localNum') ? values.localNum : latest.localNum,
    description: edited('description') ? values.description : latest.description,
    locationId: edited('locationId') ? values.locationId : latest.locationId,
    occurredOn: time ? values.occurredOn : latest.occurredOn,
    occurredOnChoice: time ? values.occurredOnChoice : latest.occurredOnChoice,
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
 * as the record has it, and an occurred-on the user did not touch exactly as stored (seconds included), in UTC.
 */
export function toUpdateRequest(
  values: IncidentFormValues,
  incident: Incident,
  zone: string,
  modes: TimeModes,
  loaded: Pick<IncidentFormValues, 'occurredOn' | 'occurredOnChoice'>,
  charges: ChargeChanges = noChargeChanges,
): UpdateIncidentRequest {
  const unchanged = values.occurredOn === loaded.occurredOn && values.occurredOnChoice === loaded.occurredOnChoice;
  const occurredOn =
    unchanged && incident.occurredOn
      ? new Date(utcInstant(incident.occurredOn)).toISOString()
      : occurredOnIso(values, zone, modes);
  return {
    incidentNum: values.incidentNum.trim(),
    cfsNum: values.cfsNum,
    localNum: values.localNum,
    description: values.description,
    locationId: values.locationId,
    occurredOn,
    occurredOnTimeZoneId: zone,
    chargeIdsToAdd: charges.add,
    chargeIdsToRemove: charges.remove,
  } satisfies UpdateIncidentRequest;
}
