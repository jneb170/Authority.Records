// The words of a property item's header (roadmap 4.13, D1 and D2): the item, then who reports it stolen, its numbers, and
// the newest report the user can open. Pure functions over answers the server already gave this user for the parts below.
// The stolen notice is the warning above the cells, in full: the cell only repeats the agency. Nothing here says that an
// item is not stolen or is on no report, since reports the user may not open can be left out.
import type { SummaryCell } from '../../components/RecordSummary';
import { lastReportOf, lastReportText, noReportNotes } from '../../components/reportWords';
import type { Source } from '../../components/sourceState';
import { formatWallDate } from '../../time/wallClock';
import { SerialStates, type Involvement, type PropertyItem, type PropertyReports } from './api';
import { itemTitle, serialText } from './display';

export interface PropertyWords {
  /** The reports of the user's agency the item is on, as the reports part reads them. */
  reports: Source<Pick<PropertyReports, 'involvements' | 'withheldReportTypes' | 'lastReport'>>;
  /** The modules the agency switched off, whose reports are withheld for that reason. */
  switchedOffModules: readonly string[] | undefined;
  /** An instant on the agency's clock. */
  when: (utc: string) => string;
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
function enteredCell(item: PropertyItem, when: PropertyWords['when'], notes: string[]): SummaryCell {
  if (!item.enteredByYourAgency)
    return { label: 'When', lines: ['Entered by another agency in your jurisdiction'], muted: true, notes };
  if (!item.createdAtUtc) return { label: 'When', lines: ['Entered by your agency'], muted: true, notes };
  return { label: 'When', lines: [when(item.createdAtUtc)], notes: ['Entered in the index', ...notes] };
}

/**
 * The newest report the user can open, by the report's own date, with every role the item has on it: stolen and later
 * recovered are two entries of one report.
 */
function whenCell(item: PropertyItem, { reports, switchedOffModules, when }: PropertyWords): SummaryCell {
  if (reports.status === 'loading') return { label: 'When', loading: true };
  const last = lastReportOf(reports);
  if (!last || reports.status !== 'read') return enteredCell(item, when, noReportNotes(reports, switchedOffModules));
  const onIt = (reports.data.involvements ?? []).filter(
    (e) => e.ownerType === last.reportType && e.ownerId === last.reportId,
  );
  const roleOf = (e: Involvement) => e.roleLabel ?? 'Role not in your list';
  return {
    label: 'When',
    lines: [
      ...onIt.filter((e) => e.involvedOn).map((e) => `${roleOf(e)}, ${formatWallDate(e.involvedOn)}`),
      ...onIt.filter((e) => !e.involvedOn).map(roleOf),
    ],
    notes: [lastReportText(last, { withDate: true })],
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
