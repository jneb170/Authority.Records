// The words of a name's header (roadmap 4.13, D1 and D2): the name, then who, what, when and where it says they are. Pure
// functions over answers the server already gave this user for the parts below. What the user may not read, or what could
// not be read, is said to be so and never "none". No identifier is here (they stay in Identification), and nothing of
// warrants or protection orders, whose own sections say what may be hidden and what to do next.
import type { Location } from '../../api/lookups';
import type { SummaryCell } from '../../components/RecordSummary';
import type { Source } from '../../components/sourceState';
import { whereCell } from '../../components/summaryCells';
import { NamePicklists, type Name } from './api';
import { phone, type LabelOf } from './nameCards';
import { ageOn, calendarDate, formatDate, formatHeight } from './nameDisplay';

export interface NameWords {
  /** The name as the page's title has it, with the suffix once its label is read. */
  title: string;
  /** The labels of the record's picklist values, as the cards below have them. */
  label: LabelOf;
  /** The label of an organization's type; undefined when it is not recorded. */
  organizationType: string | undefined;
  /** The agency's calendar date (YYYY-MM-DD), which ages are counted to. */
  today: string;
  /** An instant on the agency's clock. */
  when: (utc: string) => string;
  /** The primary photo of the Photos card; undefined when there is none, or the user may not see photos. */
  photo: string | undefined;
  /** Undefined when the name has no primary address. */
  address: Source<Location> | undefined;
}

function personCell(name: Name, { title, label, today, photo }: NameWords): SummaryCell {
  const born = calendarDate(name.dateOfBirth);
  const died = calendarDate(name.deceasedDate);
  // A living person's age is today's; a deceased one's is counted to the day they died, never on to today.
  const age = ageOn(born, died ?? today);
  const lines = [born ? `Born ${formatDate(born)}` : 'Date of birth not recorded'];
  if (died) lines.push(`Deceased ${formatDate(died)}`);
  return {
    label: 'Who',
    lines,
    muted: !born && !died,
    notes: [
      [
        ...(age === undefined ? [] : [died ? `Age ${age} at death` : `Age ${age}`]),
        label(NamePicklists.sex, name.sexId) ?? 'Sex not recorded',
        label(NamePicklists.race, name.raceId) ?? 'Race not recorded',
      ].join(', '),
    ],
    image: photo ? { src: photo, alt: `Primary photo of ${title}` } : undefined,
  };
}

function organizationCell(name: Name, { title, organizationType, photo }: NameWords): SummaryCell {
  const closed = calendarDate(name.closedOn);
  return {
    label: 'Who',
    lines: [organizationType ?? 'Type not recorded'],
    muted: !organizationType,
    notes: closed ? [`Closed on ${formatDate(closed)}`] : [],
    image: photo ? { src: photo, alt: `Primary photo of ${title}` } : undefined,
  };
}

/** What they look like: only what is recorded, since the Physical description card names each thing that is not. */
function descriptionCell(name: Name, { label }: NameWords): SummaryCell {
  const size = [formatHeight(name.heightInches), name.weightLbs ? `${name.weightLbs} lb` : undefined];
  const hair = label(NamePicklists.hairColor, name.hairColorId);
  const eyes = label(NamePicklists.eyeColor, name.eyeColorId);
  const [first, ...others] = [
    size.filter(Boolean).join(', '),
    [hair && `Hair: ${hair}`, eyes && `Eyes: ${eyes}`].filter(Boolean).join(', '),
  ].filter(Boolean);
  return first
    ? { label: 'What', lines: [first], notes: others }
    : { label: 'What', lines: ['No physical description recorded'], muted: true };
}

function phoneCell(name: Name): SummaryCell {
  const number =
    phone(name.primaryPhone, name.primaryPhoneExtension) ??
    phone(name.workPhone, name.workPhoneExtension) ??
    phone(name.otherPhone, name.otherPhoneExtension);
  return number
    ? { label: 'What', lines: [number], notes: ['Phone number'] }
    : { label: 'What', lines: ['No phone number recorded'], muted: true };
}

function whenCell(name: Name, { when }: NameWords): SummaryCell {
  const first = when(name.createdAtUtc);
  const last = when(name.updatedAtUtc);
  return {
    label: 'When',
    lines: [first],
    notes: ['First recorded in the index', ...(last === first ? [] : [`Last changed ${last}`])],
  };
}

function addressCell({ address }: NameWords): SummaryCell | undefined {
  if (!address) return { label: 'Where', lines: ['No primary address'], muted: true };
  const cell = whereCell(address);
  if (!cell || cell.loading || address.status !== 'read') return cell;
  return { ...cell, notes: [...(cell.notes ?? []), 'Primary address'] };
}

export function nameSummary(name: Name, words: NameWords) {
  const business = name.nameType === 'Business';
  return {
    headline: words.title,
    cells: [
      business ? organizationCell(name, words) : personCell(name, words),
      business ? phoneCell(name) : descriptionCell(name, words),
      whenCell(name, words),
      addressCell(words),
    ].filter((cell): cell is SummaryCell => cell !== undefined),
  };
}
