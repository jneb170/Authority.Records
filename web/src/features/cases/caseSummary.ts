// The words of the case's header (roadmap 4.13, D1 and D2): what happened, then the report's victims and arrested, the
// investigator and what is due next, when and where. Pure functions over answers the server already gave this user, worded
// with the incident header's own helpers, so a name withheld there is withheld here. A case can be open to a reader its
// report is not: what is missing for that reason says so, and nothing is claimed of a list that may leave somebody out.
import type { Location } from '../../api/lookups';
import type { SummaryCell, SummaryWarning } from '../../components/RecordSummary';
import type { Source } from '../../components/sourceState';
import { cannotRead, firstLine, whereCell } from '../../components/summaryCells';
import { formatInstant, formatInstantRange, utcInstant } from '../../time/zonedTime';
import { arrestedOf, firstOf, namesOf, victimsOf } from '../incidents/incidentSummary';
import type { IncidentNibrs } from '../incidents/nibrs/api';
import type { ReportPersons } from '../incidents/people';
import type { CaseDetail } from './api';
import { formatAgencyDate, formatInstantDate } from './caseTime';

/** The case's incident: what the header needs of it. */
export interface CaseReport {
  isDeleted: boolean;
  occurredOn?: string | null;
  occurredTo?: string | null;
}

export interface CaseSources {
  /** `hidden`: the case is open to this reader and its report is not (incidentHidden). */
  report: Source<CaseReport> | { status: 'hidden' };
  /** The report's people and its NIBRS part, by records.read. */
  persons: Source<ReportPersons>;
  nibrs: Source<IncidentNibrs>;
  /** Undefined when the report has no location. */
  location: Source<Location> | undefined;
}

export interface CaseWords {
  zone: string;
  clock: string;
}

const noReport = 'The report is not shown to you';
const noIncidents = 'Your role cannot read incidents';

type Part = Pick<Exclude<SummaryCell, { loading: true }>, 'lines' | 'notes' | 'muted'>;

/**
 * The report's victims, then who was arrested; undefined where nothing is said of them. The arrested are the report's own
 * people too, never the page's list of arrests: that list names a protected victim who was also arrested in full, so when
 * one of the arrested is withheld nothing is said of any, or the two together would say who the pseudonym is. Nor is
 * anything said when nobody is there: the server leaves out an arrest this reader may not see without saying so.
 */
function whoPart({ report, persons, nibrs }: CaseSources): Part | 'loading' | undefined {
  if (report.status === 'hidden') return { lines: [noReport], muted: true };
  if (report.status === 'notAllowed') return { lines: [noIncidents], muted: true };
  if (persons.status === 'notAllowed') return undefined;
  if (report.status === 'failed') return { lines: [cannotRead], muted: true };
  if (report.status === 'loading') return 'loading';
  // A deleted report's people are not asked for, and nothing is said of them.
  if (report.status !== 'read' || report.data.isDeleted) return undefined;
  if (persons.status === 'failed') return { lines: [cannotRead], muted: true };
  if (persons.status !== 'read') return 'loading';
  // Both, before anything is said: a business is often a victim only in the NIBRS part.
  if (nibrs.status === 'loading' || nibrs.status === 'notRead') return 'loading';
  const reported = nibrs.status === 'read' ? nibrs.data : undefined;
  const victims = victimsOf(persons.data, reported);
  const everyone = arrestedOf(persons.data);
  const arrested = everyone.some((p) => p.withheld) ? [] : everyone;
  return {
    lines: victims.length > 0 ? namesOf(victims) : [reported ? 'No victim listed' : 'Not known'],
    muted: victims.length === 0,
    notes: [
      ...(victims.length > 0 ? [victims.length === 1 ? 'Victim' : 'Victims'] : []),
      ...(reported ? [] : ['Victims in the NIBRS part could not be read']),
      ...([...victims, ...arrested].some((p) => p.protectedName) ? ['Pseudonym on file'] : []),
      ...(arrested.length > 0 ? [`Arrested: ${firstOf(arrested)}`] : []),
    ],
  };
}

function whoCell(sources: CaseSources): SummaryCell | undefined {
  const part = whoPart(sources);
  if (part === 'loading') return { label: 'Who', loading: true };
  return part && { label: 'Who', ...part };
}

function taskNote({ tasks, summary }: CaseDetail): string | SummaryWarning {
  const [next] = tasks.filter((t) => t.isOpen).sort((a, b) => a.dueOn.localeCompare(b.dueOn));
  const open = summary.openTaskCount;
  if (!next) return open > 0 ? `${open} open ${open === 1 ? 'task' : 'tasks'}` : 'No open task';
  const due = `${next.typeLabel}, due ${formatAgencyDate(next.dueOn)}`;
  return next.isOverdue ? { flag: 'Overdue', text: due, tone: 'past' } : `Next: ${due}`;
}

/** When the report says it happened, once it was read. */
function occurredNote({ report }: CaseSources, { zone, clock }: CaseWords): string[] {
  if (report.status !== 'read' || report.data.isDeleted || !report.data.occurredOn) return [];
  const { occurredOn, occurredTo } = report.data;
  const from = utcInstant(occurredOn);
  return [
    `Occurred ${occurredTo ? formatInstantRange(from, utcInstant(occurredTo), zone, clock) : formatInstant(from, zone, clock)}`,
  ];
}

function placeCell({ report, location }: CaseSources): SummaryCell | undefined {
  switch (report.status) {
    case 'hidden':
      return { label: 'Where', lines: [noReport], muted: true };
    case 'notAllowed':
      return { label: 'Where', lines: [noIncidents], muted: true };
    case 'failed':
      return { label: 'Where', lines: [cannotRead], muted: true };
    case 'loading':
      return { label: 'Where', loading: true };
    case 'notRead':
      return undefined;
    case 'read':
      return report.data.isDeleted ? undefined : whereCell(location);
  }
}

export function caseSummary(detail: CaseDetail, sources: CaseSources, words: CaseWords) {
  const { zone, clock } = words;
  const s = detail.summary;
  return {
    headline: s.topOffense || firstLine(s.incidentSummary) || 'No offense listed yet',
    cells: [
      whoCell(sources),
      {
        label: 'What',
        lines: [s.primaryInvestigatorName ?? 'Unassigned'],
        notes: [...(s.primaryInvestigatorName ? ['Primary investigator'] : []), taskNote(detail)],
      },
      {
        label: 'When',
        lines: [formatInstant(utcInstant(s.openedAtUtc), zone, clock)],
        notes: [
          'Case opened',
          ...occurredNote(sources, words),
          ...(s.assignedAtUtc ? [`Assigned ${formatInstantDate(s.assignedAtUtc, zone)}`] : []),
        ],
      },
      placeCell(sources),
    ].filter((cell): cell is SummaryCell => cell !== undefined),
  };
}
