// How the screens of the master indices speak of the reports a record is on: the name, vehicle and property pages.
import type { components } from '../api/schema.gen';
import { formatWallDate } from '../time/wallClock';
import type { Source } from './sourceState';

export type LastReport = components['schemas']['LastReportDto'];

/** An entry's owner record on a report, as the lists of reports say it: "Incident 26-004583", "Arrest 1042". */
export function reportLabel(r: { ownerType: string; ownerNumber?: string | null; ownerRecordNumber?: number | null }) {
  const number = r.ownerNumber || (r.ownerRecordNumber != null ? String(r.ownerRecordNumber) : '');
  return number ? `${r.ownerType} ${number}` : r.ownerType;
}

const reportTypePlurals: Record<string, string> = { Incident: 'incidents', Arrest: 'arrests', Citation: 'citations' };
/** Each report type's module (`ModuleCatalog` key), which the agency may switch off. */
const reportTypeModules: Record<string, string> = { Incident: 'incidents', Arrest: 'arrests', Citation: 'citations' };

/** "Incidents", "Arrests and citations", "Incidents, arrests and citations". */
function typeList(types: readonly string[]): string {
  const names = types.map((t) => reportTypePlurals[t] ?? t.toLowerCase());
  const last = names.pop() ?? '';
  const list = names.length === 0 ? last : `${names.join(', ')} and ${last}`;
  return `${list.charAt(0).toUpperCase()}${list.slice(1)}`;
}

/**
 * The report types the server withheld from a record's reports, said as their cause: the agency switched the module off
 * ("Citations are switched off for this agency."), or the user's roles do not read them ("Arrests are withheld: your
 * roles cannot read them."). Undefined when nothing is withheld.
 */
export function withheldReportsText(
  types: readonly string[],
  switchedOffModules: readonly string[] = [],
): string | undefined {
  const off = types.filter((t) => switchedOffModules.includes(reportTypeModules[t] ?? ''));
  const roles = types.filter((t) => !off.includes(t));
  const sentences = [
    roles.length > 0 ? `${typeList(roles)} are withheld: your roles cannot read them.` : '',
    off.length > 0 ? `${typeList(off)} are switched off for this agency.` : '',
  ].filter(Boolean);
  return sentences.length > 0 ? sentences.join(' ') : undefined;
}

/** What a header reads of the reports its record is on: only of those the server lists for this user. */
export interface ReportsRead {
  lastReport?: LastReport | null;
  /** The report types left out: the user's roles do not read them, or the agency switched them off. */
  withheldReportTypes: string[];
}

/**
 * A header's line for the newest report (roadmap 4.13): "Last on a report you can open: Incident 26-004583", with its date
 * where the header does not show it already. "You can open", for everybody alike: the server leaves out a newer one that
 * this user may not open without a word.
 */
export function lastReportText(last: LastReport, { withDate = false } = {}): string {
  const report = reportLabel({
    ownerType: last.reportType,
    ownerNumber: last.reportNumber,
    ownerRecordNumber: last.recordNumber,
  });
  const text = `Last on a report you can open: ${report}${last.isVoided ? ' (voided)' : ''}`;
  return withDate ? `${text}, ${formatWallDate(last.date)}` : text;
}

/**
 * A header's lines when it has no report to name, in the same words whether or not one is hidden: "listed", never "on no
 * report". The types left out are said as the lists of reports say them, and alone when they are all there are, since
 * nothing was looked at.
 *
 * `partsNotRead`: the parts of a report ("property", "vehicles") that can name the record and this user's roles do not read,
 * so that a report naming it only there was left out. That says something of the roles and nothing of the record.
 */
export function noReportNotes(
  reports: Source<ReportsRead>,
  switchedOffModules: readonly string[] | undefined,
  partsNotRead: readonly string[] = [],
): string[] {
  switch (reports.status) {
    case 'notAllowed':
      return ['Your role cannot read reports'];
    case 'failed':
      return ['Your agency’s reports could not be read'];
    case 'read': {
      const types = reports.data.withheldReportTypes;
      const withheld = withheldReportsText(types, switchedOffModules);
      const nothingRead = Object.keys(reportTypeModules).every((type) => types.includes(type));
      const parts = !nothingRead && partsNotRead.length > 0;
      return [
        ...(nothingRead ? [] : ['No report listed']),
        ...(withheld ? [withheld] : []),
        ...(parts ? [`Your role cannot read ${partsNotRead.join(' or ')} on reports`] : []),
      ];
    }
    default:
      return [];
  }
}

/** The newest report of a read; undefined without one, for whichever reason (`noReportNotes`). */
export const lastReportOf = (reports: Source<ReportsRead>): LastReport | undefined =>
  reports.status === 'read' ? (reports.data.lastReport ?? undefined) : undefined;
