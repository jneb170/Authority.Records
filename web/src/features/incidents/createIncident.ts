// Start a report (Documents/specs/web-incidents.md): one press creates the draft and saves its first page.
//  1. POST /incidents with the numbers, the description and when it was reported (all CreateIncidentRequest takes).
//  2. Only when another time, a place or charges were entered, PUT them. A Draft saves without the lock
//     (Incident.UpdateDetails checks lock ownership only past Draft), so none is taken here; the editor takes it.
//     The PUT replaces every field and refuses a blank number, so its details come from the POST's answer, which
//     carries the number the agency generated for a blank one.
// The POST is never repeated: whatever happens after it, the report exists.
import type { AgencySettings } from '../../api/agency';
import type { CreateIncidentRequest, Incident, UpdateIncidentRequest } from './api';
import { utcInstant } from '../../time/zonedTime';
import { instantIso, occurredOnIso, type IncidentFormValues } from './incidentForm';
import type { StagedCharge } from './offenses';

export interface StartReportValues extends IncidentFormValues {
  charges: StagedCharge[];
}

export type StartReportOutcome =
  /** Created, and everything entered was saved. */
  | { kind: 'created'; incident: Incident }
  /** Created, but the follow-up save failed: the values go to the editor as unsaved changes. */
  | { kind: 'partly-saved'; incident: Incident; problem: unknown }
  /** Created, but the server's read-back failed, so only the record number is known. */
  | { kind: 'no-id'; recordNumber: number };

export interface StartReportApi {
  create: (body: CreateIncidentRequest) => Promise<Incident | { recordNumber: number }>;
  save: (id: string, body: UpdateIncidentRequest) => Promise<Incident | undefined>;
}

type TimeModes = Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>;

/** The POST body. Reported on left blank is the minute the server creates the report (post-MVP item 2). */
export const toCreateRequest = (v: StartReportValues, zone: string, modes: TimeModes): CreateIncidentRequest => ({
  incidentNum: v.incidentNum.trim() || null,
  cfsNum: v.cfsNum,
  localNum: v.localNum,
  description: v.description,
  reportedOn: instantIso(v.reportedOn, v.reportedOnChoice, zone, modes),
});

/** Whether anything beyond what the POST takes was entered. */
export const needsFollowUpSave = (v: StartReportValues) =>
  Boolean(v.occurredOn) || Boolean(v.occurredTo) || Boolean(v.locationId) || v.charges.length > 0;

/** The follow-up PUT: the created record's details, plus the time, place and charges entered. */
export function toFollowUpRequest(
  v: StartReportValues,
  created: Incident,
  zone: string,
  modes: TimeModes,
): UpdateIncidentRequest {
  return {
    incidentNum: created.details.incidentNum ?? null,
    cfsNum: created.details.cfsNum ?? null,
    localNum: created.details.localNum ?? null,
    description: created.details.description ?? null,
    locationId: v.locationId,
    occurredOn: occurredOnIso(v, zone, modes),
    occurredOnTimeZoneId: zone,
    chargeIdsToAdd: v.charges.map((c) => c.id),
    chargeIdsToRemove: [],
    // The version the create answered: a record save names the version it began from (1.25 cleanup B).
    expectedVersion: created.version ?? null,
    // The officers the create named (its creator as reporting officer) stay as they are.
    officers: null,
    // The span's end as entered, and the report time as the POST stored it (post-MVP item 2).
    when: {
      occurredTo: instantIso(v.occurredTo, v.occurredToChoice, zone, modes),
      reportedOn: created.reportedOn ? new Date(utcInstant(created.reportedOn)).toISOString() : null,
    },
  } satisfies Required<UpdateIncidentRequest>;
}

/** Runs the sequence. A refused POST throws (nothing was created); anything after it is an outcome. */
export async function startReport(
  values: StartReportValues,
  zone: string,
  modes: TimeModes,
  client: StartReportApi,
): Promise<StartReportOutcome> {
  const created = await client.create(toCreateRequest(values, zone, modes));
  if (!('id' in created)) return { kind: 'no-id', recordNumber: created.recordNumber };
  if (!needsFollowUpSave(values)) return { kind: 'created', incident: created };
  try {
    const saved = await client.save(created.id, toFollowUpRequest(values, created, zone, modes));
    return { kind: 'created', incident: saved ?? created };
  } catch (problem) {
    return { kind: 'partly-saved', incident: created, problem };
  }
}
