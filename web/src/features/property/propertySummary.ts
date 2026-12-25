// The words of a property item's header (roadmap 4.13, D1 and D2): the item, then who reports it stolen, its numbers, and
// the newest report the user can open. Pure functions over answers the server already gave this user for the parts below.
// The stolen notice is the warning above the cells, in full: the cell only repeats the agency. Nothing here says that an
// item is not stolen or is on no report, since reports the user may not open can be left out.
import type { SummaryCell } from '../../components/RecordSummary';
import type { Source } from '../../components/sourceState';
import { formatWallDate } from '../../time/wallClock';
import { SerialStates, type Involvement, type PropertyItem, type PropertyReports } from './api';
import { itemTitle, reportLabel, serialText, withheldReportsText } from './display';

export interface PropertyWords {
  /** The reports of the user's agency the item is on, as the reports part reads them. */
  reports: Source<Pick<PropertyReports, 'involvements' | 'withheldReportTypes'>>;
  /** The modules the agency switched off, whose reports are withheld for that reason. */
  switchedOffModules: readonly string[] | undefined;
  /** An instant on the agency's clock. */
  when: (utc: string) => string;
  /** The date of an instant in the agency's zone. */
  dateOf: (utc: string) => string;
}

function whoCell(stolenBy: readonly string[]): SummaryCell | undefined {
  if (stolenBy.length === 0) return undefined;
  return {
    label: 'Who',
    lines: [...stolenBy],
    notes: [stolenBy.length === 1 ? 'Reports it stolen' : 'Report it stolen'],
  };
}

function serialLine(item: PropertyItem): string {
  if (item.serialNumberState === SerialStates.known) return `Serial ${serialText(item)}`;
  return item.serialNumberState === SerialStates.none ? 'No serial number' : 'Serial number unknown';
}

function whatCell(item: PropertyItem): SummaryCell {
  const look = [item.color, item.caliber && `Caliber ${item.caliber}`].filter(Boolean).join(', ');
  return {
    label: 'What',
    lines: [serialLine(item)],
    muted: item.serialNumberState !== SerialStates.known,
    notes: [
      ...(item.ownerAppliedNumber ? [`Owner-applied number ${item.ownerAppliedNumber}`] : []),
      ...(look ? [look] : []),
    ],
  };
}

/** When the item was entered, which only the agency that entered it is told (1.10 D16). */
function enteredCell(item: PropertyItem, when: PropertyWords['when'], notes: string[] = []): SummaryCell {
  if (!item.enteredByYourAgency)
    return { label: 'When', lines: ['Entered by another agency in your jurisdiction'], muted: true, notes };
  if (!item.createdAtUtc) return { label: 'When', lines: ['Entered by your agency'], muted: true, notes };
  return { label: 'When', lines: [when(item.createdAtUtc)], notes: ['Entered in the index', ...notes] };
}

/**
 * The newest report the user can open, with every role the item has on it: stolen and later recovered are two entries of
 * one report, and the server puts one without a date by the day it was added, which can be after the other's.
 */
function whenCell(item: PropertyItem, words: PropertyWords): SummaryCell {
  const { reports, when, dateOf } = words;
  if (reports.status === 'loading') return { label: 'When', loading: true };
  if (reports.status === 'failed') return enteredCell(item, when, ['Your agency’s reports could not be read']);
  if (reports.status === 'notAllowed') return enteredCell(item, when, ['Your role cannot read reports']);
  if (reports.status !== 'read') return enteredCell(item, when);
  const entries = reports.data.involvements ?? [];
  // The server's order: the newest first.
  const newest = entries[0];
  if (!newest) {
    // In the reports part's own words: which types were left out, and why.
    const withheld = withheldReportsText(reports.data.withheldReportTypes, words.switchedOffModules);
    return enteredCell(item, when, withheld ? [withheld] : []);
  }
  const onIt = entries.filter((e) => e.ownerType === newest.ownerType && e.ownerId === newest.ownerId);
  const dated = onIt.filter((e) => e.involvedOn);
  const roleOf = (e: Involvement) => e.roleLabel ?? 'Role not in your list';
  return {
    label: 'When',
    lines: [
      ...dated.map((e) => `${roleOf(e)}, ${formatWallDate(e.involvedOn)}`),
      ...onIt.filter((e) => !e.involvedOn).map(roleOf),
    ],
    notes: [
      `Newest report you can open: ${reportLabel(newest)}`,
      ...(dated.length === 0 ? [`Added to it ${dateOf(newest.linkedAtUtc)}`] : []),
    ],
  };
}

export function propertySummary(item: PropertyItem, words: PropertyWords) {
  return {
    headline: itemTitle(item),
    cells: [whoCell(item.reportedStolenBy ?? []), whatCell(item), whenCell(item, words)].filter(
      (cell): cell is SummaryCell => cell !== undefined,
    ),
  };
}
