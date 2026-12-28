// The officers of record (post-MVP item 1): an incident's reporting officer and assisting officers, and an arrest's
// arresting, transporting and assisting officers. Staged on screen as the charges are, and sent whole with the save
// (UpdateIncidentRequest.officers, UpdateArrestRequest.officers); not sent, they stay as they are.
import type { OfficerOfRecord, OfficerOfRecordRequest } from './api';

export const OfficerRoles = {
  reporting: 'Reporting',
  arresting: 'Arresting',
  transporting: 'Transporting',
  assisting: 'Assisting',
} as const;

/** The most assisting officers on one report or arrest (OfficerOfRecord.MaxAssisting). */
export const maxAssisting = 20;

/** What a record calls its officers (OfficerOfRecordRoles.For): the one who answers for it, and whether it has a driver. */
export interface OfficerParts {
  /** The record the officers are on, which says whose list of officers to offer (officerChoicesQuery). */
  record: 'incident' | 'arrest' | 'field-contact';
  /** The role that answers for the record, works on it as its writer does and is never taken off, only replaced. */
  answering: typeof OfficerRoles.reporting | typeof OfficerRoles.arresting;
  answeringLabel: string;
  answeringHelp: string;
  /** An arrest names who took the arrestee in (one transporting officer); a report does not. */
  transporting: boolean;
  /** "report" or "arrest", as a sentence names the record. */
  noun: string;
  /** The answering officer is shown and not chosen here (a new field contact is its writer's). */
  answeringFixed?: boolean;
}

export const incidentOfficerParts: OfficerParts = {
  record: 'incident',
  answering: OfficerRoles.reporting,
  answeringLabel: 'Reporting officer',
  answeringHelp: 'Answers for the report and works on it as its writer does. Whoever created it, unless changed.',
  transporting: false,
  noun: 'report',
};

export const arrestOfficerParts: OfficerParts = {
  record: 'arrest',
  answering: OfficerRoles.arresting,
  answeringLabel: 'Arresting officer',
  answeringHelp: 'Answers for the arrest and works on it as its writer does. Whoever created it, unless changed.',
  transporting: true,
  noun: 'arrest',
};

/** A field contact's (roadmap 1.17). `mayName` is false where its reporting officer cannot be changed now. */
export const fieldContactOfficerParts = (mayName: boolean): OfficerParts => ({
  record: 'field-contact',
  answering: OfficerRoles.reporting,
  answeringLabel: 'Reporting officer',
  answeringHelp: 'Answers for the contact and works on it as its writer does. Whoever created it, unless changed.',
  transporting: false,
  noun: 'contact',
  answeringFixed: !mayName,
});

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

/** The record's officers as it keeps them: the reporting or arresting officer first, then transporting, then assisting. */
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

const isAnswering = (role: string) => role === OfficerRoles.reporting || role === OfficerRoles.arresting;
const rank = (role: string) => (isAnswering(role) ? 0 : role === OfficerRoles.transporting ? 1 : 2);

/** "Name (#badge)", with the other agency after it, as the print names the officer. */
export function describeOfficer(o: Pick<StagedOfficer, 'name' | 'badgeNumber' | 'otherAgency'>): string {
  return `${o.name}${o.badgeNumber ? ` (#${o.badgeNumber})` : ''}${o.otherAgency ? `, ${o.otherAgency}` : ''}`;
}

export const reportingOf = (list: readonly StagedOfficer[]) => list.find((o) => o.role === OfficerRoles.reporting);
/** The officer who answers for the record: the report's reporting officer or the arrest's arresting officer. */
export const answeringOf = (list: readonly StagedOfficer[]) => list.find((o) => isAnswering(o.role));
export const transportingOf = (list: readonly StagedOfficer[]) =>
  list.find((o) => o.role === OfficerRoles.transporting);
export const assistingOf = (list: readonly StagedOfficer[]) => list.filter((o) => o.role === OfficerRoles.assisting);

const inOrder = (
  answering: StagedOfficer | undefined,
  transporting: StagedOfficer | undefined,
  assisting: readonly StagedOfficer[],
): StagedOfficer[] => [...(answering ? [answering] : []), ...(transporting ? [transporting] : []), ...assisting];

/**
 * Makes `officer` the record's answering officer (`role`, the reporting officer unless given); one who was assisting moves
 * up rather than being named twice. The transporting officer stays, even the same user (an arresting officer may drive).
 */
export function setAnswering(
  list: readonly StagedOfficer[],
  officer: Omit<StagedOfficer, 'role'>,
  role: OfficerParts['answering'] = OfficerRoles.reporting,
): StagedOfficer[] {
  const assisting = assistingOf(list).filter((o) => !(officer.userId && o.userId === officer.userId));
  return inOrder({ ...officer, role, otherAgency: null }, transportingOf(list), assisting);
}

/** Makes `officer` the reporting officer (setAnswering for a report). */
export const setReporting = (list: readonly StagedOfficer[], officer: Omit<StagedOfficer, 'role'>) =>
  setAnswering(list, officer, OfficerRoles.reporting);

/** An officer of another agency as the server tells two apart: name, agency and badge, spacing and letter case aside. */
const typedKey = (o: Pick<StagedOfficer, 'name' | 'badgeNumber' | 'otherAgency'>) =>
  [o.name, o.otherAgency ?? '', o.badgeNumber ?? '']
    .map((part) => part.trim().split(/\s+/).join(' ').toUpperCase())
    .join('\u001f');

const sameOfficer = (a: Omit<StagedOfficer, 'role'>, b: Omit<StagedOfficer, 'role'>) =>
  a.userId ? a.userId === b.userId : !b.userId && typedKey(a) === typedKey(b);

/** Whether `officer` is already named in any part (the same agency user, or the same officer of another agency). */
export const isNamed = (list: readonly StagedOfficer[], officer: Omit<StagedOfficer, 'role'>) =>
  list.some((o) => sameOfficer(o, officer));

/**
 * Makes `officer` the arrest's transporting officer, or names none (null); one who was assisting moves over rather than
 * being named twice (RecordOfficers.Validated refuses an assisting officer named in another part as `officers.repeated`).
 */
export function setTransporting(
  list: readonly StagedOfficer[],
  officer: Omit<StagedOfficer, 'role'> | null,
): StagedOfficer[] {
  const assisting = officer ? assistingOf(list).filter((o) => !sameOfficer(o, officer)) : assistingOf(list);
  return inOrder(answeringOf(list), officer ? { ...officer, role: OfficerRoles.transporting } : undefined, assisting);
}

/**
 * Adds an assisting officer at the end; the same agency user, an officer already named in another part, or the same
 * officer of another agency (RecordOfficers.Validated refuses them as `officers.repeated`) is not added twice.
 */
export function addAssisting(list: readonly StagedOfficer[], officer: Omit<StagedOfficer, 'role'>): StagedOfficer[] {
  if (assistingOf(list).length >= maxAssisting) return [...list];
  if (isNamed(list, officer)) return [...list];
  return [...list, { ...officer, role: OfficerRoles.assisting }];
}

/** Takes the assisting officer at `index` (of the assisting officers) off; the other parts stay. */
export function removeAssisting(list: readonly StagedOfficer[], index: number): StagedOfficer[] {
  return inOrder(
    answeringOf(list),
    transportingOf(list),
    assistingOf(list).filter((_, i) => i !== index),
  );
}

/** The save's `officers`: an agency user by id alone, an officer of another agency by name, agency and badge. */
export function toOfficersRequest(list: readonly StagedOfficer[]): OfficerOfRecordRequest[] {
  return list.map((o) =>
    o.userId
      ? { role: o.role, userId: o.userId }
      : { role: o.role, name: o.name, otherAgency: o.otherAgency ?? null, badgeNumber: o.badgeNumber ?? null },
  );
}

/** Two lists say the same officers in the same roles and order: nothing for a save to send. */
export const sameOfficers = (a: readonly StagedOfficer[], b: readonly StagedOfficer[]) =>
  JSON.stringify(toOfficersRequest(a)) === JSON.stringify(toOfficersRequest(b));
