// The log and correction form of a records request (Documents/specs/1.19-records-release.md, D3 and D4). Zod checks only
// what needs no server, each rule naming what it mirrors (RequestValidation and LogReleaseRequestValidator in
// Modules.Records.Application/Release/Requests/ReleaseRequestCommands.cs); the server works out every date and stays
// the authority. The requester's details go only in the body, never in a URL, and the audit trail omits them.
import { z } from 'zod';
import { offsetMinutes, resolveLocal, toLocalInput, toOffsetIso, utcInstant } from '../../time/zonedTime';
import { serverFieldKey } from '../../components/form';
import type { LogReleaseRequestBody, ReleaseRequest, UpdateReleaseRequestBody } from './api';

/** An incident the request names, as the form shows it. */
export interface NamedIncident {
  id: string;
  label: string;
}

export interface RequestFormValues {
  requesterName: string;
  requesterKind: string;
  requesterOrganization: string;
  requesterContact: string;
  receivedVia: string;
  /** When it arrived, on the agency's clock ("2026-12-01T09:30"). */
  receivedAt: string;
  /** Only a mailed request whose receipt date cannot be established. */
  postmarkedOn: string;
  description: string;
  incidents: NamedIncident[];
  /** A due date set by hand, never later than the law's (the server keeps the earlier). */
  dueOn: string;
}

const date = /^\d{4}-\d{2}-\d{2}$/;

/** How far a received time may run ahead of the server's clock (ReleaseRequests.ClockSkew). */
const clockSkewMs = 5 * 60_000;

export function requestSchema(timeZone: string, now: () => number = Date.now) {
  return z
    .object({
      // ReleaseRequests.RequesterNameMaxLength, RequesterOrganizationMaxLength, RequesterContactMaxLength.
      requesterName: z.string().trim().min(1, 'Enter who asked.').max(200, 'At most 200 characters.'),
      requesterKind: z.string().min(1, 'Choose the kind of requester.'),
      requesterOrganization: z.string().trim().max(200, 'At most 200 characters.'),
      requesterContact: z.string().trim().max(500, 'At most 500 characters.'),
      receivedVia: z.string().min(1, 'Choose how it arrived.'),
      receivedAt: z
        .string()
        .min(1, 'Enter when it arrived.')
        .refine((v) => resolveLocal(v, timeZone) !== undefined, 'Enter a date and time.')
        .refine((v) => (instantOf(v, timeZone) ?? 0) <= now() + clockSkewMs, 'It cannot have arrived in the future.'),
      // Only a mailed request has a postmark (LogReleaseRequestValidator): the field shows only for Mail, and the body
      // leaves it out otherwise (toLogBody), so a date typed before the channel changed is ignored, not an error.
      postmarkedOn: z.string(),
      // ReleaseRequests.DescriptionMaxLength.
      description: z.string().trim().min(1, 'Say what was asked for.').max(4000, 'At most 4,000 characters.'),
      // ReleaseRequests.MaxRecordLinks.
      incidents: z
        .array(z.object({ id: z.string(), label: z.string() }))
        .max(50, 'A request names at most 50 incidents.'),
      dueOn: z.string().refine((v) => v === '' || date.test(v), 'Enter a date.'),
    })
    .refine((v) => v.receivedVia !== 'Mail' || v.postmarkedOn === '' || date.test(v.postmarkedOn), {
      path: ['postmarkedOn'],
      message: 'Enter a date.',
    });
}

/**
 * The instant the agency's clock read `local`. A time in the repeated hour of a clock change is read as the earlier
 * one: an earlier receipt only brings the deadlines forward (D4, "the earlier date is the safe one").
 */
function resolved(local: string, timeZone: string): { instant: number; offset: number } | undefined {
  const r = resolveLocal(local, timeZone);
  if (!r) return undefined;
  return r.kind === 'exact' ? r : r.kind === 'ambiguous' ? r.earlier : r.shifted;
}

const instantOf = (local: string, timeZone: string) => resolved(local, timeZone)?.instant;

export const receivedIso = (local: string, timeZone: string) => {
  const r = resolved(local, timeZone);
  return r ? toOffsetIso(r.instant, r.offset) : undefined;
};

export function emptyRequest(timeZone: string, now: number = Date.now()): RequestFormValues {
  return {
    requesterName: '',
    requesterKind: '',
    requesterOrganization: '',
    requesterContact: '',
    receivedVia: '',
    receivedAt: toLocalInput(now, timeZone),
    postmarkedOn: '',
    description: '',
    incidents: [],
    dueOn: '',
  };
}

/** The form for a correction: the request as it was read, its incidents labelled by number. */
export function requestValues(r: ReleaseRequest, timeZone: string): RequestFormValues {
  return {
    requesterName: r.requesterName,
    requesterKind: r.requesterKind,
    requesterOrganization: r.requesterOrganization ?? '',
    requesterContact: r.requesterContact ?? '',
    receivedVia: r.receivedVia,
    receivedAt: toLocalInput(utcInstant(r.receivedAtUtc), timeZone),
    postmarkedOn: r.postmarkedOn ?? '',
    description: r.description,
    incidents: (r.incidents ?? []).map((i) => ({ id: i.id, label: incidentLabel(i) })),
    dueOn: r.dates.dueOnSetByHand ?? '',
  };
}

export const incidentLabel = (i: { incidentNumber?: string | null; recordNumber: number }) =>
  i.incidentNumber ? `Incident ${i.incidentNumber}` : `Incident record ${i.recordNumber}`;

const blankToUndefined = (v: string) => (v.trim() === '' ? undefined : v.trim());

export function toLogBody(v: RequestFormValues, timeZone: string): LogReleaseRequestBody {
  return {
    requesterName: v.requesterName.trim(),
    requesterKind: v.requesterKind,
    requesterOrganization: blankToUndefined(v.requesterOrganization),
    requesterContact: blankToUndefined(v.requesterContact),
    receivedVia: v.receivedVia,
    receivedAt: receivedIso(v.receivedAt, timeZone),
    postmarkedOn: v.receivedVia === 'Mail' ? blankToUndefined(v.postmarkedOn) : undefined,
    description: v.description.trim(),
    incidentIds: v.incidents.map((i) => i.id),
    dueOn: blankToUndefined(v.dueOn),
  } satisfies LogReleaseRequestBody;
}

/**
 * A correction replaces every field: a field left blank is cleared, and the incidents sent are the ones the request
 * names that the clerk can see (the server keeps those they cannot see as they are).
 */
export function toUpdateBody(
  v: RequestFormValues,
  timeZone: string,
  expectedVersion: string,
  original?: Pick<ReleaseRequest, 'receivedAtUtc'>,
): UpdateReleaseRequestBody {
  return {
    ...toLogBody(v, timeZone),
    receivedAt: untouchedReceipt(v, timeZone, original) ?? receivedIso(v.receivedAt, timeZone) ?? '',
    incidentIds: v.incidents.map((i) => i.id),
    expectedVersion,
  } satisfies UpdateReleaseRequestBody;
}

/**
 * The received instant as the request has it, to the second, when the clerk left the field as the form showed it: the
 * field holds minutes only, and a time in a repeated hour would otherwise move to the earlier one.
 */
function untouchedReceipt(v: RequestFormValues, timeZone: string, original?: Pick<ReleaseRequest, 'receivedAtUtc'>) {
  if (!original) return undefined;
  const instant = utcInstant(original.receivedAtUtc);
  return v.receivedAt === toLocalInput(instant, timeZone)
    ? toOffsetIso(instant, offsetMinutes(timeZone, instant))
    : undefined;
}

/** The validator's property names, as the form's fields. */
export function serverField(serverName: string): keyof RequestFormValues | undefined {
  switch (serverFieldKey(serverName)) {
    case 'requestername':
      return 'requesterName';
    case 'requesterkind':
      return 'requesterKind';
    case 'requesterorganization':
      return 'requesterOrganization';
    case 'requestercontact':
      return 'requesterContact';
    case 'receivedvia':
      return 'receivedVia';
    case 'receivedat':
    case 'receivedatutc':
      return 'receivedAt';
    case 'postmarkedon':
      return 'postmarkedOn';
    case 'description':
      return 'description';
    case 'incidentids':
      return 'incidents';
    case 'dueon':
      return 'dueOn';
    default:
      return undefined;
  }
}

export const fieldLabels: Record<keyof RequestFormValues, string> = {
  requesterName: 'Requester',
  requesterKind: 'Kind of requester',
  requesterOrganization: 'Organization',
  requesterContact: 'Contact details',
  receivedVia: 'How it arrived',
  receivedAt: 'Received at',
  postmarkedOn: 'Postmark date',
  description: 'What was asked for',
  incidents: 'Incidents the request names',
  dueOn: 'Due date set by hand',
};
