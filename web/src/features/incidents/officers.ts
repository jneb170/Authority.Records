// The officers of record on an incident (post-MVP item 1): its reporting officer and assisting officers. Staged on screen
// as the charges are, and sent whole with the save (UpdateIncidentRequest.officers); not sent, they stay as they are.
import type { OfficerOfRecord, OfficerOfRecordRequest } from './api';

export const OfficerRoles = { reporting: 'Reporting', assisting: 'Assisting' } as const;

/** The most assisting officers on one report (OfficerOfRecord.MaxAssisting). */
export const maxAssisting = 20;

/** The longest name, agency and badge the server keeps (OfficerOfRecord, Personnel). */
export const officerLimits = { name: 120, agency: 120, badge: 20 } as const;

/** One officer as the screen stages them: an agency user (userId), or an officer of another agency (otherAgency). */
export interface StagedOfficer {
  role: string;
  userId?: string | null | undefined;
  name: string;
  badgeNumber?: string | null | undefined;
  otherAgency?: string | null | undefined;
}

/** The report's officers as it keeps them, the reporting officer first. */
export function fromRecord(officers: readonly OfficerOfRecord[] | null | undefined): StagedOfficer[] {
  return [...(officers ?? [])]
    .sort((a, b) => rank(a.role) - rank(b.role))
    .map((o) => ({
      role: o.role,
      userId: o.userId,
      name: o.name,
      badgeNumber: o.badgeNumber,
      otherAgency: o.otherAgency,
    }));
}

const rank = (role: string) => (role === OfficerRoles.reporting ? 0 : 1);

/** "Name (#badge)", with the other agency after it, as the print names the officer. */
export function describeOfficer(o: Pick<StagedOfficer, 'name' | 'badgeNumber' | 'otherAgency'>): string {
  return `${o.name}${o.badgeNumber ? ` (#${o.badgeNumber})` : ''}${o.otherAgency ? `, ${o.otherAgency}` : ''}`;
}

export const reportingOf = (list: readonly StagedOfficer[]) => list.find((o) => o.role === OfficerRoles.reporting);
export const assistingOf = (list: readonly StagedOfficer[]) => list.filter((o) => o.role === OfficerRoles.assisting);

/** Makes `officer` the reporting officer; one who was assisting moves up rather than being named twice. */
export function setReporting(list: readonly StagedOfficer[], officer: Omit<StagedOfficer, 'role'>): StagedOfficer[] {
  const assisting = assistingOf(list).filter((o) => !(officer.userId && o.userId === officer.userId));
  return [{ ...officer, role: OfficerRoles.reporting, otherAgency: null }, ...assisting];
}

/** An officer of another agency as the server tells two apart: name, agency and badge, spacing and letter case aside. */
const typedKey = (o: Pick<StagedOfficer, 'name' | 'badgeNumber' | 'otherAgency'>) =>
  [o.name, o.otherAgency ?? '', o.badgeNumber ?? '']
    .map((part) => part.trim().split(/\s+/).join(' ').toUpperCase())
    .join('\u001f');

/**
 * Adds an assisting officer at the end; the same agency user, the reporting officer, or the same officer of another agency
 * (IncidentOfficers.Validated refuses them as `officers.repeated`) is not added twice.
 */
export function addAssisting(list: readonly StagedOfficer[], officer: Omit<StagedOfficer, 'role'>): StagedOfficer[] {
  if (assistingOf(list).length >= maxAssisting) return [...list];
  if (officer.userId && list.some((o) => o.userId === officer.userId)) return [...list];
  if (!officer.userId && list.some((o) => !o.userId && typedKey(o) === typedKey(officer))) return [...list];
  return [...list, { ...officer, role: OfficerRoles.assisting }];
}

/** Takes the assisting officer at `index` (of the assisting officers) off. */
export function removeAssisting(list: readonly StagedOfficer[], index: number): StagedOfficer[] {
  const reporting = reportingOf(list);
  const assisting = assistingOf(list).filter((_, i) => i !== index);
  return reporting ? [reporting, ...assisting] : assisting;
}

/** The save's `officers`: an agency user by id alone, an officer of another agency by name, agency and badge. */
export function toOfficersRequest(list: readonly StagedOfficer[]): OfficerOfRecordRequest[] {
  return list.map((o) =>
    o.userId
      ? { role: o.role, userId: o.userId }
      : { role: o.role, name: o.name, otherAgency: o.otherAgency ?? null, badgeNumber: o.badgeNumber ?? null },
  );
}
