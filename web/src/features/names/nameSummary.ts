// The words of a name's header (roadmap 4.13, D1 and D2): the name, then who, what, when and where it says they are. Pure
// functions over answers the server already gave this user for the parts below. What the user may not read, or what could
// not be read, is said to be so and never "none". No identifier is here (they stay in Identification), and nothing of
// warrants or protection orders, whose own sections say what may be hidden and what to do next.
import type { Location } from '../../api/lookups';
import { locationLine, locationSub } from '../../components/LocationPicker';
import type { SummaryCell } from '../../components/RecordSummary';
import { lastReportOf, lastReportText, noReportNotes, type ReportsRead } from '../../components/reportWords';
import type { Source } from '../../components/sourceState';
import { whereCell } from '../../components/summaryCells';
import { formatWallDate } from '../../time/wallClock';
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
  /**
   * The photo of the Photos card to show: its primary one, else its first. The server leaves out a photo this user may
   * not see without saying so, so the first is not called the primary. Undefined when there is none.
   */
  photo: { src: string; isPrimary: boolean } | undefined;
  /** The newest report of the user's agency that names them, among those the user may open. */
  reports: Source<ReportsRead>;
  /** Whether the user reads the property and the vehicles on a report, which can name the person as their owner or driver. */
  canReadProperty: boolean;
  canReadVehicles: boolean;
  /** The modules the agency switched off, whose reports are withheld for that reason. */
  switchedOffModules: readonly string[] | undefined;
  /** Undefined when the name has no primary address. */
  address: Source<Location> | undefined;
}

const imageOf = ({ photo, title }: NameWords) =>
  photo && { src: photo.src, alt: `${photo.isPrimary ? 'Primary photo' : 'Photo'} of ${title}` };

function personCell(name: Name, words: NameWords): SummaryCell {
  const { label, today } = words;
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
    image: imageOf(words),
  };
}

function organizationCell(name: Name, words: NameWords): SummaryCell {
  const { organizationType } = words;
  const closed = calendarDate(name.closedOn);
  return {
    label: 'Who',
    lines: [organizationType ?? 'Type not recorded'],
    muted: !organizationType,
    notes: closed ? [`Closed on ${formatDate(closed)}`] : [],
    image: imageOf(words),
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
    : { label: 'What', lines: ['Height, weight, hair and eyes not recorded'], muted: true };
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

/**
 * When they were last on a report this user may open, and when the name was first recorded. Without such a report, the record's
 * own times, and nothing that tells whether another report is hidden.
 */
function whenCell(name: Name, words: NameWords): SummaryCell {
  const { reports, switchedOffModules, when } = words;
  if (reports.status === 'loading') return { label: 'When', loading: true };
  const first = when(name.createdAtUtc);
  const report = lastReportOf(reports);
  if (report)
    return {
      label: 'When',
      lines: [formatWallDate(report.date)],
      notes: [lastReportText(report), `First recorded in the index ${first}`],
    };
  const last = when(name.updatedAtUtc);
  const notRead = [...(words.canReadProperty ? [] : ['property']), ...(words.canReadVehicles ? [] : ['vehicles'])];
  return {
    label: 'When',
    lines: [first],
    notes: [
      'First recorded in the index',
      ...(last === first ? [] : [`Last changed ${last}`]),
      ...noReportNotes(reports, switchedOffModules, notRead),
    ],
  };
}

/**
 * The primary address, in the words of the Addresses card and no more: the line the server writes for the location, the city
 * and the ZIP. The place's name and description are not added to it: beside this person's name, one marked "[Withheld]" would
 * say who it stands for. For a place that is not a street address that line is itself its name, description or coordinates, as
 * the server shows them to this user, here as in the card.
 */
function addressCell({ address }: NameWords): SummaryCell | undefined {
  if (!address) return { label: 'Where', lines: ['No primary address'], muted: true };
  if (address.status !== 'read') return whereCell(address);
  const line = locationLine(address.data);
  return {
    label: 'Where',
    lines: [line || 'No street address listed'],
    muted: !line,
    notes: [locationSub(address.data), 'Primary address'].filter(Boolean),
  };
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
