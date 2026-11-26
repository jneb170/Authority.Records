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

// Column sizes (IncidentConfiguration, IncidentReadModelConfiguration) and CreateIncidentCommandValidator's 500 for
// the description; IncidentDetails.razor marks the incident number required. On create it may be blank:
// CreateIncidentHandler then takes the agency's next number (`numberRequired: false`).
export const incidentFormSchema = (zone: string, modes: TimeModes, { numberRequired = true } = {}) =>
  z
    .object({
      incidentNum: numberRequired
        ? z.string().trim().min(1, 'Enter the incident number.').max(30, 'Must be 30 characters or fewer.')
        : z.string().trim().max(30, 'Must be 30 characters or fewer.'),
      cfsNum: z.string().max(30, 'Must be 30 characters or fewer.'),
      localNum: z.string().max(30, 'Must be 30 characters or fewer.'),
      description: z.string().max(500, 'Must be 500 characters or fewer.'),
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
