// The words of the arrest's header (roadmap 4.13, D1 and D2): the charge, then the arrested person, the charges and the
// custody, when and where. Pure functions over answers the server already gave this user for the parts below. What the
// user may not read, or what could not be read, is said to be so and never "none".
import type { Location } from '../../api/lookups';
import type { SummaryCell, SummaryWarning } from '../../components/RecordSummary';
import type { Source } from '../../components/sourceState';
import { cannotRead, whereCell } from '../../components/summaryCells';
import type { Arrest, ArrestCustodyRecord, RecordCharge } from './api';
import type { ClockLine } from './custodyClocks';
import { askedOf, custodyLabels, typedFrom } from './custodyForm';
import { ageOn, formatWallClock } from './wallClock';

export interface ArrestSources {
  charges: Source<RecordCharge[]>;
  custody: Source<ArrestCustodyRecord>;
  /** The label of the copy's sex; undefined when none is recorded. */
  sex: Source<string> | undefined;
  /** Undefined when the arrest has no location. */
  location: Source<Location> | undefined;
}

export interface ArrestWords {
  /** The arrested person as the page names them; undefined when nobody is linked, or the server sent no name. */
  name: string | undefined;
  /** The arrest's time on the clock of its own zone. */
  arrestedAt: string;
  /** The custody clock to read first, as the Custody part words it (useCustodyClocks). */
  clock: ClockLine | undefined;
  timeDisplayFormat: string;
}

type Arrested = Pick<Arrest, 'atTimeOfName' | 'nameId' | 'arrestedAt' | 'primaryMugshotUrl' | 'recordNumber' | 'areas'>;

/** "Robbery + 2 more", in the order the arrest lists its charges. */
export function firstCharge(charges: readonly Pick<RecordCharge, 'offenseName'>[]): string | undefined {
  const [first, ...others] = charges;
  return first && (others.length > 0 ? `${first.offenseName} + ${others.length} more` : first.offenseName);
}

function headlineOf(charges: ArrestSources['charges']): string {
  if (charges.status === 'loading') return 'Loading the charge…';
  // The What cell says why there is no charge to name.
  if (charges.status !== 'read') return 'Arrest report';
  return firstCharge(charges.data) ?? 'No charge listed yet';
}

function sexText(sex: ArrestSources['sex']): string {
  if (!sex) return 'sex not recorded';
  if (sex.status === 'read') return sex.data;
  return sex.status === 'loading' ? '…' : 'sex not available';
}

function whoCell(arrest: Arrested, { sex }: ArrestSources, name: string | undefined): SummaryCell {
  const copy = arrest.atTimeOfName;
  const age = ageOn(copy?.dateOfBirth, arrest.arrestedAt);
  return {
    label: 'Who',
    // Linked and not named: the Details part then links the record without its name.
    lines: [name ?? (arrest.nameId ? 'Name not shown to you' : 'No linked name')],
    muted: !name,
    // From the copy made at the time, so with no copy nothing is said of either.
    notes: !copy
      ? []
      : copy.nameType === 'Business'
        ? ['Business']
        : [`${age === undefined ? 'Age not recorded' : `Age ${age} at arrest`}, ${sexText(sex)}`],
    image: arrest.primaryMugshotUrl
      ? { src: arrest.primaryMugshotUrl, alt: `Mugshot of ${name ?? `Arrest #${arrest.recordNumber}`}` }
      : undefined,
  };
}

/** Where the person is, from the custody record's answer alone, and the clock that presses most. */
function custodyNotes(custody: ArrestSources['custody'], { clock, timeDisplayFormat }: ArrestWords) {
  if (custody.status === 'failed') return ['Custody could not be read'];
  if (custody.status !== 'read') return [];
  const record = custody.data;
  // No clock is not "released": one that was met in time is gone.
  const notes: (string | SummaryWarning)[] = [
    record.answers.find((a) => a.code === record.answer)?.label ?? 'Where the person went is not recorded',
  ];
  const released = record.releasedAt;
  if (released && askedOf(record, typedFrom(record)).has('releasedAt'))
    notes.push(
      `${custodyLabels(record.answer ?? '').releasedAt} ${formatWallClock(released.at, released.zone, timeDisplayFormat)}`,
    );
  if (clock) {
    notes.push(
      clock.flag ? { flag: clock.flag, text: clock.text, tone: clock.state === 'past' ? 'past' : 'due' } : clock.text,
    );
    // What the line rests on, as the Custody part says under it: a juvenile counted as if they were at the office.
    if (clock.note) notes.push(clock.note);
  }
  return notes;
}

function whatCell({ charges, custody }: ArrestSources, words: ArrestWords): SummaryCell {
  if (charges.status === 'loading' || custody.status === 'loading') return { label: 'What', loading: true };
  const notes = custodyNotes(custody, words);
  if (charges.status === 'notAllowed')
    return { label: 'What', lines: ['Your role cannot read charges'], muted: true, notes };
  if (charges.status !== 'read')
    return { label: 'What', lines: [charges.status === 'failed' ? cannotRead : 'Not known'], muted: true, notes };
  const count = charges.data.length;
  return {
    label: 'What',
    lines: [count === 0 ? 'No charges listed' : count === 1 ? '1 charge' : `${count} charges`],
    muted: count === 0,
    notes,
  };
}

export function arrestSummary(arrest: Arrested, sources: ArrestSources, words: ArrestWords) {
  return {
    headline: headlineOf(sources.charges),
    cells: [
      whoCell(arrest, sources, words.name),
      whatCell(sources, words),
      { label: 'When', lines: [words.arrestedAt], notes: ['Arrested'] },
      whereCell(sources.location, arrest.areas),
    ].filter((cell): cell is SummaryCell => cell !== undefined),
  };
}
