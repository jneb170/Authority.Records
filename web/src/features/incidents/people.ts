// The people on an incident (spec web-incidents, PR 5b; GET/POST /api/v1/incidents/{id}/persons, 1.25 slice F): who
// is on the report in which role ("Victim 1"), with the report's copy of each as the name record described them when
// they were added, and the people of the report's linked arrests and citations. Putting a person on the report, saving
// their row, refreshing the copy and taking them off take no lock on the incident (the involvement commands take none,
// as the report's property does); what the section offers follows the server's rules (ReportPersonRules, the review
// freeze), mirrored in peopleRules below. The server still decides, and a refusal is shown as it comes.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { incidentKeys, type Incident, type IncidentReview } from './api';

export type ReportPersons = components['schemas']['ReportPersonsDto'];
export type ReportPerson = components['schemas']['ReportPersonDto'];
export type ReportPersonSnapshot = components['schemas']['ReportPersonSnapshotDto'];
export type LinkedArrestee = components['schemas']['LinkedArresteeDto'];
export type UpdateReportPersonRequest = components['schemas']['UpdateReportPersonRequest'];

/** The agency's roles for a person on a report (PicklistTypes.NameInvolvementRole). */
export const personRolePicklist = 'NameInvolvementRole';

/** The server's limits (PersonAge.Maximum, NameInvolvement.DescriptionMaxLength). */
export const personLimits = { age: 120, description: 2000 } as const;

export const personsKey = (incidentId: string) => [...incidentKeys.detail(incidentId), 'persons'] as const;

export const incidentPersonsQuery = (incidentId: string) =>
  queryOptions({
    queryKey: personsKey(incidentId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/persons', { signal, params: { path: { id: incidentId } } })),
  });

/** Puts a person from the name index on the report in a role; `linkedToExisting` when they were already in that role. */
export const linkPerson = (incidentId: string, nameId: string, roleId: string) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/persons', { params: { path: { id: incidentId } }, body: { nameId, roleId } }),
  );

/** Saves the whole row; a change of role moves the person to a new entry with the next number (a new id). */
export const updatePerson = (incidentId: string, involvementId: string, body: UpdateReportPersonRequest) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/persons/{involvementId}', {
      params: { path: { id: incidentId, involvementId } },
      body,
    }),
  );

/** Replaces the report's copy of the person with the name record as it is now. */
export const refreshPerson = (incidentId: string, involvementId: string) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/persons/{involvementId}/refresh', {
      params: { path: { id: incidentId, involvementId } },
    }),
  );

/** Takes the person off the report; the entry is kept as history and its number is not reused. */
export const removePerson = (incidentId: string, involvementId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/incidents/{id}/persons/{involvementId}', {
      params: { path: { id: incidentId, involvementId } },
    }),
  );

export interface PeopleRules {
  /** Whether a person may be put on the report: needs a name search (name.read) and a role (picklist.read). */
  canAdd: boolean;
  /**
   * Whether a person from the Recent panel may be put in the Add form (roadmap 5.1). The name search leaves out a victim whose
   * name is kept from the user; the panel has one whose own record the user opened, and adding them says whether they are on
   * the report. So only for a user who finds them without the panel: by "New name…" (name.write), or because they may see the
   * name. By the user's role alone, never by the person, which would tell.
   */
  takesRecent: boolean;
  /** Whether a person's row (role, statement, estimated age, description at the time) may be saved. */
  canEdit: boolean;
  /** Whether the role can be chosen in the row (the agency's roles need picklist.read); otherwise it is kept. */
  canChooseRole: boolean;
  /** Whether the report's copy of a person may be replaced from the name record: Draft and Open reports, name.read. */
  canRefresh: boolean;
  /** Whether a person may be taken off the report. */
  canRemove: boolean;
  /** Why nothing, or less than a writer would expect, can change here; for the user. */
  reason: string | undefined;
}

const none: PeopleRules = {
  canAdd: false,
  takesRecent: false,
  canEdit: false,
  canChooseRole: false,
  canRefresh: false,
  canRemove: false,
  reason: undefined,
};

/** Whether this user has an amendment of the report open (the review lists it while their lock holds). */
export function hasOpenAmendment(review: IncidentReview | undefined, user: CurrentUser): boolean {
  return review?.amendments.some((a) => a.isOpen && a.userId === user.userId) ?? false;
}

/**
 * What the People section offers, from the user's permissions and the report's state, as the server decides it:
 * every change needs records.write; a voided or archived report takes none (InvolvementRules, ReportPersonRules), nor
 * does one waiting for review (incident.review.pending); an approved report takes one only under this user's open
 * amendment (incident.amendment.required: Modify asks why and opens it); a closed report keeps its copies (no refresh).
 * Linking and refreshing copy the name record, so they need name.read.
 */
export function peopleRules(
  incident: Pick<Incident, 'status' | 'isDeleted' | 'isVoided' | 'reviewStatus'>,
  user: CurrentUser,
  { amendmentOpen, canModify }: { amendmentOpen: boolean; canModify: boolean },
): PeopleRules {
  if (!hasPermission(user, Permissions.recordsWrite)) return none;
  if (incident.isDeleted) return { ...none, reason: 'This report is deleted, so its people cannot change.' };
  if (incident.isVoided) return { ...none, reason: 'This report is voided, so its people cannot change.' };
  if (incident.status === 'Archived')
    return { ...none, reason: 'This report is archived, so its people cannot change.' };
  if (incident.reviewStatus === 'Pending')
    return {
      ...none,
      reason: 'This report is waiting for review, so its people cannot change until it is returned or approved.',
    };
  if (incident.reviewStatus === 'Approved' && !amendmentOpen)
    return {
      ...none,
      reason: canModify
        ? 'This report is approved. To change its people, press Modify and say why: the change is an amendment.'
        : 'This report is approved, so its people cannot change.',
    };
  const names = hasPermission(user, Permissions.nameRead);
  const picklists = hasPermission(user, Permissions.picklistRead);
  const open = incident.status === 'Draft' || incident.status === 'Open';
  const missing = [
    !names && 'Your role cannot read the name index, so no one can be added here and no copy refreshed.',
    names && !picklists && "Your role cannot read the agency's picklists, so no role can be chosen for a person here.",
  ].filter(Boolean);
  return {
    canAdd: names && picklists,
    takesRecent:
      names &&
      picklists &&
      (hasPermission(user, Permissions.nameWrite) || hasPermission(user, Permissions.recordsPseudonym)),
    canEdit: true,
    canChooseRole: picklists,
    canRefresh: names && open,
    canRemove: true,
    reason: missing.length > 0 ? missing.join(' ') : undefined,
  };
}

/** "Victim 1": the role and the person's number in it. */
export function roleText(p: Pick<ReportPerson, 'roleLabel' | 'sequenceNumber'>): string {
  return `${p.roleLabel ?? 'Person'} ${p.sequenceNumber}`;
}

/** The person as the report names them: the report's copy, or the record number when the report has no copy. */
export function personName(p: Pick<ReportPerson, 'snapshot' | 'nameRecordNumber'>): string {
  return p.snapshot?.displayName ?? (p.nameRecordNumber != null ? `Name No. ${p.nameRecordNumber}` : 'Person');
}

/** "Nov 20, 2026" for a calendar date the API sends as a date-time ("2026-11-20T00:00:00"). */
export function formatCalendarDate(value: string | null | undefined): string | undefined {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(value ?? '');
  if (!m) return undefined;
  const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  return `${months[Number(m[2]) - 1]} ${Number(m[3])}, ${m[1]}`;
}

/** "Nov 20, 1990 (36)": the date of birth with the age on the report's date, when known. */
export function dateAndAge(dateOfBirth: string | null | undefined, age: number | null | undefined): string {
  const date = formatCalendarDate(dateOfBirth);
  if (!date) return '—';
  return age != null ? `${date} (${age})` : date;
}

/** The date of birth and age from the report's copy, or the estimate given for someone without one. */
export function ageText(
  p: Pick<ReportPerson, 'snapshot' | 'ageAtTime' | 'estimatedAgeLow' | 'estimatedAgeHigh'>,
): string {
  if (p.snapshot?.dateOfBirth) return dateAndAge(p.snapshot.dateOfBirth, p.ageAtTime);
  if (p.estimatedAgeLow != null)
    return p.estimatedAgeHigh != null && p.estimatedAgeHigh !== p.estimatedAgeLow
      ? `About ${p.estimatedAgeLow} to ${p.estimatedAgeHigh}`
      : `About ${p.estimatedAgeLow}`;
  return '—';
}

/** "Male / White", leaving out what is not recorded; "—" when nothing is. */
export function joinParts(...parts: (string | null | undefined)[]): string {
  const text = parts.filter((p) => p && p.trim()).join(' / ');
  return text || '—';
}

/** The body description from the report's copy: height, weight, hair, eyes, skin, ethnicity. */
export function describeBody(s: ReportPersonSnapshot): string {
  const parts: string[] = [];
  if (s.heightInches != null) parts.push(`${Math.floor(s.heightInches / 12)}′${s.heightInches % 12}″`);
  if (s.weightLbs != null) parts.push(`${s.weightLbs} lbs`);
  if (s.hairColor?.trim()) parts.push(`${s.hairColor} hair`);
  if (s.eyeColor?.trim()) parts.push(`${s.eyeColor} eyes`);
  if (s.skinTone?.trim()) parts.push(`${s.skinTone} skin`);
  if (s.ethnicity?.trim()) parts.push(s.ethnicity);
  return parts.length > 0 ? parts.join(', ') : '—';
}

/** A phone number with its extension. */
export function phoneText(s: Pick<ReportPersonSnapshot, 'phone' | 'phoneExtension'>): string {
  if (!s.phone) return '—';
  return s.phoneExtension?.trim() ? `${s.phone} ext. ${s.phoneExtension}` : s.phone;
}

/**
 * Whether an estimated age may be given: for someone whose date of birth the report does not have, never a business
 * (NameInvolvement.UpdatePersonDetails refuses both with report.person.age).
 */
export function takesEstimatedAge(p: Pick<ReportPerson, 'snapshot'>): boolean {
  return !p.snapshot || (p.snapshot.nameType !== 'Business' && !p.snapshot.dateOfBirth);
}

export interface PersonRowValues {
  roleId: string;
  /** '' for not recorded. */
  statement: '' | 'yes' | 'no';
  ageLow: string;
  ageHigh: string;
  description: string;
}

export type PersonRowField = keyof PersonRowValues;

/**
 * The row as an editor opened on it, with what the screen withheld (roadmap 1.27 follow-up): an editor sends the incident
 * version of a read whose row is still this, so the report's own save meanwhile does not refuse it, while a withdrawn
 * victim pseudonym, which shows the row in full, does.
 */
export function personRowSnapshot(p: ReportPerson): string {
  return JSON.stringify([
    p.roleId,
    p.statementTaken ?? null,
    p.estimatedAgeLow ?? null,
    p.estimatedAgeHigh ?? null,
    p.descriptionAtTime ?? null,
    p.descriptionWithheld ?? false,
    p.nameWithheld ?? false,
  ]);
}

export function personRowValues(p: ReportPerson): PersonRowValues {
  return {
    roleId: p.roleId,
    statement: p.statementTaken == null ? '' : p.statementTaken ? 'yes' : 'no',
    ageLow: p.estimatedAgeLow?.toString() ?? '',
    ageHigh: p.estimatedAgeHigh?.toString() ?? '',
    description: p.descriptionAtTime ?? '',
  };
}

/** A whole number of years as typed, or undefined when it is not one. */
function years(text: string): number | undefined {
  const t = text.trim();
  return /^\d{1,3}$/.test(t) ? Number(t) : undefined;
}

/**
 * The row's problems before it is sent, as the server's validator states them (UpdateReportPersonCommandValidator),
 * so a user fixing one sees the same words the server would answer with.
 */
export function personRowIssues(v: PersonRowValues, takesAge: boolean): Partial<Record<PersonRowField, string>> {
  const issues: Partial<Record<PersonRowField, string>> = {};
  if (!v.roleId) issues.roleId = 'Role is required.';
  if (takesAge) {
    const range = `An estimated age must be between 0 and ${personLimits.age}.`;
    // Not a number at all never reaches the server's validator: said here in words of the same kind.
    const notYears = 'An estimated age must be a whole number of years.';
    const low = years(v.ageLow);
    const high = years(v.ageHigh);
    const ageIssue = (text: string, age: number | undefined) =>
      !text.trim() ? undefined : age === undefined ? notYears : age > personLimits.age ? range : undefined;
    const lowIssue = ageIssue(v.ageLow, low);
    const highIssue = ageIssue(v.ageHigh, high);
    if (lowIssue) issues.ageLow = lowIssue;
    if (highIssue) issues.ageHigh = highIssue;
    if (!issues.ageLow && !issues.ageHigh && low !== undefined && high !== undefined && low > high)
      issues.ageLow = 'The lower estimated age cannot be above the higher one.';
  }
  if (v.description.trim().length > personLimits.description)
    issues.description = `The description at the time cannot be longer than ${personLimits.description} characters.`;
  return issues;
}

/** The request for a row whose values have no issues. An estimate is sent only where one may be given. */
export function toUpdateRequest(v: PersonRowValues, takesAge: boolean): UpdateReportPersonRequest {
  return {
    roleId: v.roleId,
    statementTaken: v.statement === '' ? null : v.statement === 'yes',
    estimatedAgeLow: takesAge ? (years(v.ageLow) ?? null) : null,
    estimatedAgeHigh: takesAge ? (years(v.ageHigh) ?? null) : null,
    descriptionAtTime: v.description.trim() || null,
  };
}

/** The row field a server validation error names (UpdateReportPersonRequest's properties), if any. */
export function personRowFieldFor(serverName: string): PersonRowField | undefined {
  switch ((serverName.split('.').pop() ?? serverName).toLowerCase()) {
    case 'roleid':
      return 'roleId';
    case 'estimatedagelow':
      return 'ageLow';
    case 'estimatedagehigh':
      return 'ageHigh';
    case 'descriptionattime':
      return 'description';
    case 'statementtaken':
      return 'statement';
    default:
      return undefined;
  }
}
