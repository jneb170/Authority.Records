// The words of the citation's header (roadmap 4.13, D1 and D2): the violation, then the defendant, the court date, when and
// where. Pure functions over answers the server already gave this user for the parts below. What the user may not read, or
// what could not be read, is said to be so and never "none".
import type { Location } from '../../api/lookups';
import type { SummaryCell } from '../../components/RecordSummary';
import type { Source } from '../../components/sourceState';
import { whereCell } from '../../components/summaryCells';
import { formatWallClock, formatWallDate } from '../../time/wallClock';
import { snapshotName, type Citation, type RecordCharge } from './api';

export interface CitationSources {
  charges: Source<RecordCharge[]>;
  /** The label of the court; undefined when none is chosen. */
  court: Source<string> | undefined;
  /** Undefined when the citation has no place. */
  location: Source<Location> | undefined;
}

type Cited = Pick<Citation, 'atTimeOfName' | 'offenseDetails' | 'courtAppearanceZone' | 'isIssued' | 'areas'>;

/**
 * The violation the citation is written for, or its first charge. The first is a line of its own on the citation, so how
 * many charges there are is said apart from it, never as so many "more".
 */
function headlineOf(citation: Cited, charges: CitationSources['charges']): { headline: string; sentence?: string } {
  const primary = citation.offenseDetails?.primaryViolationDescription?.trim();
  if (primary) return { headline: primary };
  if (charges.status === 'loading') return { headline: 'Loading the violation…' };
  // Why there is no violation to name, which nothing else in the header says.
  if (charges.status === 'notAllowed')
    return {
      headline: 'No primary violation listed',
      sentence: 'Your role cannot read charges, so they are not shown.',
    };
  if (charges.status === 'failed')
    return { headline: 'No primary violation listed', sentence: 'The charges could not be read.' };
  if (charges.status !== 'read') return { headline: 'No primary violation listed' };
  const [first, ...others] = charges.data;
  if (!first) return { headline: 'No violation listed yet' };
  return { headline: others.length > 0 ? `${first.offenseName} + ${others.length} more` : first.offenseName };
}

/**
 * The defendant from the copy made at the time alone, as the Defendant part has them: `defendantName` is the name index's
 * own for a reader of names, which says who they are now, not who was cited.
 */
function whoCell({ atTimeOfName: copy }: Cited): SummaryCell {
  const name = snapshotName(copy);
  return {
    label: 'Who',
    lines: [name ?? 'No defendant recorded'],
    muted: !name,
    notes: !copy
      ? []
      : copy.nameType === 'Business'
        ? ['Business']
        : [copy.dateOfBirth ? `Born ${formatWallDate(copy.dateOfBirth)}` : 'Date of birth not recorded'],
  };
}

function courtText(court: CitationSources['court']): string {
  if (!court) return 'No court recorded';
  if (court.status === 'read') return court.data;
  return court.status === 'loading' ? 'Loading the court…' : 'Court not available';
}

function whatCell(citation: Cited, { charges, court }: CitationSources, clock: string): SummaryCell {
  const at = citation.offenseDetails?.courtAppearanceDateTime;
  const count = charges.status === 'read' ? charges.data.length : 0;
  return {
    label: 'What',
    // The court's own docket time, never resolved to an instant.
    lines: [at ? `Appear by ${formatWallClock(at, citation.courtAppearanceZone, clock)}` : 'No court date'],
    muted: !at,
    notes: [
      courtText(court),
      ...(count > 1 && citation.offenseDetails?.primaryViolationDescription?.trim() ? [`${count} charges`] : []),
    ],
  };
}

/** The place, and the words the officer wrote of it, which are the citation's own whoever may read locations. */
function placeCell(citation: Cited, location: CitationSources['location']): SummaryCell | undefined {
  const written = citation.offenseDetails?.occurredAtText?.trim();
  const cell = whereCell(location, citation.areas);
  if (!written || !cell || cell.loading) return cell;
  if (!location) return { label: 'Where', lines: [written] };
  return { ...cell, notes: [...(cell.notes ?? []), written] };
}

export function citationSummary(
  citation: Cited,
  sources: CitationSources,
  { issuedAt, timeDisplayFormat }: { issuedAt: string; timeDisplayFormat: string },
) {
  return {
    ...headlineOf(citation, sources.charges),
    cells: [
      whoCell(citation),
      whatCell(citation, sources, timeDisplayFormat),
      { label: 'When', lines: [issuedAt], notes: [citation.isIssued ? 'Issued' : 'Issue date'] },
      placeCell(citation, sources.location),
    ].filter((cell): cell is SummaryCell => cell !== undefined),
  };
}
