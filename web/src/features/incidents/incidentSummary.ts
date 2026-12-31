// The words of the incident's header (roadmap 4.13, D1 and D2): what the report is, then who, what, when and where. Pure
// functions over answers the server already gave this user for the parts below, worded with the parts' own helpers, so a
// name or an address withheld there is withheld here. Two rules hold throughout: what the user may not read, or what
// could not be read, is said to be so and never "none"; and an absence is claimed only as "listed", since the server can
// leave a record out without saying so.
import type { components } from '../../api/schema.gen';
import { locationLine } from '../../components/LocationPicker';
import type { SummaryCell } from '../../components/RecordSummary';
import type { Read, Source } from '../../components/sourceState';
import { cannotRead, whereCell } from '../../components/summaryCells';
import { formatInstant, formatInstantDates, formatInstantRange, utcInstant } from '../../time/zonedTime';
import type { Location } from '../../api/lookups';
import { itemTitle } from '../property/display';
import type { ReportProperty } from '../property/api';
import type { ReportVehicles } from '../vehicles/api';
import { vehicleTitle } from '../vehicles/display';
import type { Incident } from './api';
import { isCrimeDraft, noCrimeDraftName } from './entry/draftType';
import { checkedOnRole, foundItemRole, missingRoleValues } from './entry/noCrime';
import type { IncidentNibrs } from './nibrs/api';
import { personName, type LinkedArrestee, type ReportPerson, type ReportPersons } from './people';

export type ReportCharge = components['schemas']['RecordChargeDto'];

/** What the header is composed from: the parts' own reads (IncidentScreen.tsx), each with where it stands. */
export interface IncidentSources {
  charges: Source<ReportCharge[]>;
  persons: Source<ReportPersons>;
  nibrs: Source<IncidentNibrs>;
  property: Source<ReportProperty[]>;
  vehicles: Source<ReportVehicles>;
  /** Undefined when the report has no location. */
  location: Source<Location> | undefined;
}

export interface SummaryReader {
  /** name.read and arrest.read: without either, somebody on the report may be missing from what the user was given. */
  readsNames: boolean;
  readsArrests: boolean;
}

export interface IncidentSummary {
  headline: string;
  /** One sentence; undefined while a word it needs is on its way, withheld or unreadable. */
  sentence: string | undefined;
  cells: SummaryCell[];
}

/** NameInvolvementRole values (the picklist's defaults). An agency's own roles are neither. */
const Roles = { victim: 'Victim', reporting: 'ReportingParty', suspect: 'Suspect', arrestee: 'Arrestee' } as const;

/** The property roles that say something was taken, damaged or seized (PropertyInvolvementRoles), with the word for it. */
const losses: Record<string, string> = {
  '7': 'stolen',
  '4': 'damaged',
  '2': 'burned',
  '3': 'counterfeited or forged',
  '6': 'seized',
};

/** The NIBRS victim type that is nobody: left out. */
const society = 'S';

/** NIBRS victim types that are not a person, and what to call one whose name is not shown. */
const organizations: Record<string, string> = {
  B: 'A business',
  F: 'A financial institution',
  G: 'A government body',
  R: 'A religious organization',
};

const noId = '00000000-0000-0000-0000-000000000000';
const idOf = (id: string | null | undefined) => (id && id !== noId ? id : undefined);

const read = <T>(source: Source<T>): source is Read<T> => source.status === 'read';

/** The charges, the most serious first: by offense level (0 is a capital felony), then in the report's order. */
export function bySeverity(charges: readonly ReportCharge[]): ReportCharge[] {
  // A copy, and a stable sort: charges of one level keep the report's order. One with no level goes last.
  return [...charges].sort((a, b) => levelOf(a) - levelOf(b));
}
const levelOf = (c: ReportCharge) => Number(c.offenseLevel ?? Number.MAX_SAFE_INTEGER);

/**
 * What a report with no offense is about, by what is on it (the type it began from is gone past Draft, E5): somebody missing,
 * or property found. `plain` is one that owes no offense: either of those, a draft begun from a type that is no crime, or any
 * report past Draft. An offense is a charge or one in the NIBRS part; a draft begun from a crime's type owes one too.
 */
function noOffenseOf(incident: Incident, { charges, persons, property, nibrs }: IncidentSources) {
  if (!read(charges) || charges.data.length > 0 || isCrimeDraft(incident)) return undefined;
  if (read(nibrs) && nibrs.data.offenses.length > 0) return undefined;
  const missing = read(persons) ? missingOf(persons.data) : [];
  const items = read(property) ? property.data : [];
  // Something taken or damaged says more than something found, and the What cell leads with it.
  const found = missing.length === 0 && lossesOf(items).length === 0 ? foundOf(items) : [];
  const draftName = noCrimeDraftName(incident);
  const plain =
    missing.length > 0 || found.length > 0 || Boolean(draftName) || (read(nibrs) && incident.status !== 'Draft');
  return { missing, found, draftName, plain };
}

/** Whether a part that says what a report with no offense is about is still on its way. */
const awaited = ({ persons, property, nibrs }: IncidentSources) =>
  [persons, property, nibrs].some((source) => source.status === 'loading');

/** Whoever is missing, a runaway among them, each once. */
function missingOf(persons: ReportPersons): Somebody[] {
  return once(persons.people.filter((p) => missingRoleValues.includes(p.roleValue ?? '')).map(personOf));
}

const foundOf = (property: ReportProperty[]) => property.filter((entry) => entry.roleValue === foundItemRole);

function headlineOf(incident: Incident, sources: IncidentSources): string {
  // While the offenses are on their way the title is the plain one, never a sentence about loading. Where they
  // cannot be read, the line under it says why there is no offense to name (`sentenceOf`).
  const { charges, persons } = sources;
  if (!read(charges)) return 'Incident report';
  const [first, ...others] = bySeverity(charges.data);
  if (first) return others.length > 0 ? `${first.offenseName} + ${others.length} more` : first.offenseName;
  // Nothing is said of the report until the parts that could name it have arrived.
  if (awaited(sources)) return 'Incident report';
  const about = noOffenseOf(incident, sources);
  if (about?.missing.length) {
    const runaways = read(persons) && persons.data.people.every((p) => p.roleValue !== 'MissingPerson');
    return `${runaways ? 'Runaway' : 'Missing person'}: ${firstOf(about.missing)}`;
  }
  const [item, ...moreItems] = about?.found ?? [];
  if (item) return `Found property: ${itemTitle(item)}${moreItems.length > 0 ? ` + ${moreItems.length} more` : ''}`;
  if (about?.draftName) return about.draftName;
  return about?.plain ? 'Incident report' : 'No offense listed yet';
}

/** Somebody on the report, by the text its part shows. */
export interface Somebody {
  id: string | undefined;
  name: string;
  /** Shown with their true name, and a pseudonym to use on what leaves. */
  protectedName?: boolean;
}

function personOf(p: ReportPerson): Somebody {
  const name = p.snapshot?.isUnidentified
    ? 'Unidentified'
    : p.nameWithheld && !p.snapshot?.displayName
      ? 'Name withheld'
      : personName(p);
  return {
    id: idOf(p.nameId),
    name,
    protectedName: Boolean(p.pseudonym) && !p.nameWithheld,
  };
}

function arresteeOf(a: LinkedArrestee): Somebody {
  return {
    id: idOf(a.nameId),
    name: a.nameWithheld && !a.displayName ? 'Name withheld' : a.displayName,
    protectedName: Boolean(a.pseudonym) && !a.nameWithheld,
  };
}

/** Words that stand for anybody: two people shown as "Name withheld" are two, unless a record says they are one. */
const nobodysName = new Set(['Name withheld', 'Unidentified', 'Not named', ...Object.values(organizations)]);

const same = (p: Somebody, q: Somebody) =>
  p.id !== undefined && q.id !== undefined ? p.id === q.id : p.name === q.name;

/** Each once: by the name record, or by the text where one comes without its record (a withheld name does). */
function once(people: Somebody[]): Somebody[] {
  return people.filter(
    (p, i) =>
      !people
        .slice(0, i)
        .some((q) => same(p, q) && (!nobodysName.has(p.name) || (p.id !== undefined && p.id === q.id))),
  );
}

/** Two lists of the same people as one: whoever is in both, by the same measure, is taken from the first alone. */
function joined(first: Somebody[], second: Somebody[]): Somebody[] {
  const unmatched = [...first];
  const more = second.filter((p) => {
    const at = unmatched.findIndex((q) => same(p, q));
    if (at < 0) return true;
    unmatched.splice(at, 1);
    return false;
  });
  return [...first, ...more];
}

const inRole = (persons: ReportPersons, role: string) => persons.people.filter((p) => p.roleValue === role);

/**
 * The victims: the People part's, and from the NIBRS part the organizations, and a person whose name it shows by a record
 * that no victim in People has, by the text of their own row where People has them in another role. One it shows with no
 * record (a pseudonym) or with no name may be one People lists, so they are added only when People lists no victim, where
 * leaving them out would say there is none. A record that comes without its name counts as no record: the name is not this
 * user's to read, and the NIBRS part shows the two alike.
 */
export function victimsOf(persons: ReportPersons, nibrs: IncidentNibrs | undefined): Somebody[] {
  const listed = inRole(persons, Roles.victim).map(personOf);
  const taken = new Set(listed.map((p) => p.id));
  const anOrganization = persons.people.some(
    (p) => p.roleValue === Roles.victim && p.snapshot?.nameType === 'Business',
  );
  const added = (nibrs?.victims ?? []).flatMap((v): Somebody[] => {
    const id = v.nameDisplay ? idOf(v.details.nameId) : undefined;
    const kind = organizations[v.details.victimType ?? ''];
    if (id) {
      if (taken.has(id)) return [];
      const row = persons.people.find((p) => idOf(p.nameId) === id);
      return [row ? personOf(row) : { id, name: v.nameDisplay ?? '' }];
    }
    if (kind) {
      // An organization with neither a record nor a name is the one People lists, as far as anyone can tell from here.
      return !v.nameDisplay && anOrganization ? [] : [{ id, name: v.nameDisplay ?? kind }];
    }
    if (listed.length > 0 || v.details.victimType === society) return [];
    return [{ id, name: v.nameDisplay ?? 'Not named' }];
  });
  return once([...listed, ...added]);
}

/** Who was arrested: the linked arrests' people and the People part's arrestees; a linked citation's defendant is not. */
export function arrestedOf(persons: ReportPersons): Somebody[] {
  return joined(
    once(persons.arrestees.filter((a) => a.recordType === 'Arrest').map(arresteeOf)),
    once(inRole(persons, Roles.arrestee).map(personOf)),
  );
}

function suspectsOf(persons: ReportPersons, nibrs: IncidentNibrs | undefined): Somebody[] {
  const listed = inRole(persons, Roles.suspect).map(personOf);
  if (listed.length > 0) return once(listed);
  return once(
    (nibrs?.offenders ?? [])
      .filter((o) => !o.isUnknown && o.nameDisplay)
      .map((o) => ({ id: idOf(o.details.nameId), name: o.nameDisplay ?? '' })),
  );
}

/** "Patel, Priya + 2 more". */
export const firstOf = (people: Somebody[]) =>
  `${people[0]?.name ?? ''}${people.length > 1 ? ` + ${people.length - 1} more` : ''}`;

/** Two names, then how many more: a report with twenty victims keeps its header. */
export function namesOf(people: Somebody[]): string[] {
  const shown = people.slice(0, people.length === 3 ? 3 : 2);
  const more = people.length - shown.length;
  return [...shown.map((p) => p.name), ...(more > 0 ? [`+ ${more} more`] : [])];
}

function whoCell(incident: Incident, sources: IncidentSources, reader: SummaryReader): SummaryCell | undefined {
  const { persons, nibrs } = sources;
  if (persons.status === 'notRead') return undefined;
  if (persons.status === 'notAllowed') return { label: 'Who', lines: ['Your role cannot read names'], muted: true };
  if (persons.status === 'failed') return { label: 'Who', lines: [cannotRead], muted: true };
  // Both, before anything is said: a business is often a victim only in the NIBRS part.
  if (persons.status === 'loading' || nibrs.status === 'loading') return { label: 'Who', loading: true };
  const reported = read(nibrs) ? nibrs.data : undefined;
  const victims = victimsOf(persons.data, reported);
  const about = noOffenseOf(incident, sources);
  const missing = about?.missing ?? [];
  const reporting = once(inRole(persons.data, Roles.reporting).map(personOf));
  // With no offense and no victim, whoever the report is about (checked on) comes before whoever told of it.
  const involved = about && victims.length === 0 ? once(inRole(persons.data, checkedOnRole).map(personOf)) : [];
  const [main, one, many] =
    missing.length > 0
      ? [missing, 'Missing', 'Missing']
      : victims.length > 0
        ? [victims, 'Victim', 'Victims']
        : involved.length > 0
          ? [involved, 'Involved', 'Involved']
          : [reporting, 'Reporting party', 'Reporting parties'];
  const notes: string[] = [];
  if (main.length > 0) notes.push(main.length === 1 ? one : many);
  if ((main === missing || main === involved) && reporting.length > 0) notes.push(`Reported by: ${firstOf(reporting)}`);
  // A victim beside whoever is missing (a parent a child was taken from) stays in the header.
  const others = main === missing ? victims.filter((v) => !missing.some((m) => same(m, v))) : [];
  if (others.length > 0) notes.push(`${others.length === 1 ? 'Victim' : 'Victims'}: ${firstOf(others)}`);
  if (!reported) notes.push('Victims in the NIBRS part could not be read');
  const arrested = arrestedOf(persons.data);
  const suspects = suspectsOf(persons.data, reported);
  const accused = arrested.length > 0 ? arrested : suspects;
  const named = main === missing || main === involved ? [...main, ...reporting, ...others] : main;
  if ([...named, ...accused].some((p) => p.protectedName)) notes.push('Pseudonym on file');
  if (arrested.length > 0) notes.push(`Arrested: ${firstOf(arrested)}`);
  else if (suspects.length > 0) notes.push(`Suspect: ${firstOf(suspects)}`);
  // Said only when nothing could have been left out for this user's role.
  else if (!about?.plain && reported && reader.readsNames && reader.readsArrests && nobodyAccused(reported))
    notes.push('No suspect listed');
  return {
    label: 'Who',
    lines:
      main.length > 0
        ? namesOf(main)
        : [!reported ? 'Not known' : about?.plain ? 'No person listed' : 'No victim listed'],
    muted: main.length === 0,
    notes,
  };
}

/** The NIBRS part lists no arrestee, and no offender but the unknown one. */
const nobodyAccused = (nibrs: IncidentNibrs) =>
  nibrs.arrestees.length === 0 && nibrs.offenders.every((o) => o.isUnknown);

/** What the items' roles come to, once each: an item can be on the report as stolen and as recovered. */
function lossesOf(property: ReportProperty[]) {
  const seen = new Set<number>();
  return property.filter((entry) => {
    if (!losses[entry.roleValue] || seen.has(entry.itemNumber)) return false;
    seen.add(entry.itemNumber);
    return true;
  });
}

/** Each vehicle once: one can be on the report in two roles. One that comes without its record is counted by itself. */
const eachVehicle = (rows: ReportVehicles['vehicles']) =>
  rows.filter((row, i) => !idOf(row.vehicleId) || rows.findIndex((other) => other.vehicleId === row.vehicleId) === i);

function whatCell(incident: Incident, sources: IncidentSources): SummaryCell | undefined {
  const { charges, property, vehicles } = sources;
  if (property.status === 'loading') return { label: 'What', loading: true };
  const lost = read(property) ? lossesOf(property.data) : [];
  const [first, ...others] = lost;
  if (first) {
    const known = lost.filter((entry) => !entry.isValueUnknown && entry.value != null);
    const total = known.reduce((sum, entry) => sum + Number(entry.value), 0);
    const worth = known.length > 0 ? `$${total.toLocaleString('en-US')}` : undefined;
    const unknown = lost.length - known.length;
    return {
      label: 'What',
      lines: [
        `${itemTitle(first)} ${losses[first.roleValue]}`,
        ...(others.length > 0 ? [`+ ${others.length} more ${others.length === 1 ? 'item' : 'items'}`] : []),
      ],
      notes: [
        worth && unknown > 0
          ? `${worth}, and ${unknown} of unknown value`
          : worth
            ? `${worth}${lost.length > 1 ? ' in all' : ''}`
            : 'Value not known',
      ],
    };
  }
  if (charges.status === 'loading') return { label: 'What', loading: true };
  if (charges.status === 'notRead' && property.status === 'notRead') return undefined;
  if (read(charges) && charges.data.length === 0 && awaited(sources)) return { label: 'What', loading: true };
  const notes: string[] = [];
  if (property.status === 'notAllowed') notes.push('Your role cannot read property');
  if (property.status === 'failed') notes.push('Property could not be read');
  // The vehicles on the report, where nothing was taken: a crash, a stop, a pursuit is about one.
  const [vehicle, ...moreVehicles] = read(vehicles) ? eachVehicle(vehicles.data.vehicles) : [];
  if (vehicle)
    notes.push(
      `${vehicle.roleLabel}: ${vehicleTitle(vehicle)}${moreVehicles.length > 0 ? ` + ${moreVehicles.length} more` : ''}`,
    );
  if (charges.status === 'notAllowed')
    return { label: 'What', lines: ['Your role cannot read charges'], muted: true, notes };
  if (!read(charges)) return { label: 'What', lines: [cannotRead], muted: true, notes };
  const [offense] = bySeverity(charges.data);
  if (offense)
    return offense.levelLabel
      ? { label: 'What', lines: [offense.levelLabel], notes }
      : { label: 'What', lines: ['Offense level not listed'], muted: true, notes };
  const about = noOffenseOf(incident, sources);
  if (about?.plain) {
    // No offense is owed, so none is said to be missing: what was found, else the vehicle, else what could not be read.
    const [item, ...moreItems] = about.found;
    if (item)
      return {
        label: 'What',
        lines: [
          `${itemTitle(item)} found`,
          ...(moreItems.length > 0 ? [`+ ${moreItems.length} more ${moreItems.length === 1 ? 'item' : 'items'}`] : []),
        ],
        notes,
      };
    return notes.length > 0 ? { label: 'What', lines: notes, muted: !vehicle } : undefined;
  }
  // "Nothing" only when the property and the vehicles were read too, and neither has anything.
  const nothing = read(property) && property.data.length === 0 && read(vehicles) && !vehicle;
  return { label: 'What', lines: [nothing ? 'Nothing listed yet' : 'No offense listed yet'], muted: true, notes };
}

type Occurred = Pick<Incident, 'occurredOn' | 'occurredTo' | 'reportedOn'>;

export function whenCell(incident: Occurred, zone: string, clock: string): SummaryCell {
  const { occurredOn, occurredTo, reportedOn } = incident;
  return {
    label: 'When',
    lines: [
      !occurredOn
        ? 'No date or time yet'
        : occurredTo
          ? formatInstantRange(utcInstant(occurredOn), utcInstant(occurredTo), zone, clock)
          : formatInstant(utcInstant(occurredOn), zone, clock),
    ],
    muted: !occurredOn,
    notes: reportedOn ? [`Reported ${formatInstant(utcInstant(reportedOn), zone, clock)}`] : [],
  };
}

/** How far the report is through its approval; nothing where the agency asks for none. */
const reviewWords: Record<string, string> = {
  NotSubmitted: 'Not submitted for review yet',
  Pending: 'Waiting for review',
  Returned: 'Returned to its author',
  Approved: 'Approved',
  Amended: 'Amended, and to be approved again',
  Reopened: 'Reopened',
};

/**
 * Where and when, whether anybody was arrested, and how far the report is through its approval: words the headline, the
 * cells and the review notice have. It names nobody. Left out whole when one of its words cannot be read, so a sentence
 * is never quietly missing part of what it would say.
 */
function sentenceOf(incident: Incident, sources: IncidentSources, zone: string, needsApproval: boolean | undefined) {
  const { charges, persons, location } = sources;
  // The headline has no offense to name: why, which nothing else in the header says.
  if (charges.status === 'notAllowed') return 'Your role cannot read charges, so the offense is not shown.';
  if (charges.status === 'failed') return 'The offense could not be read.';
  if (!read(persons) || (location && !read(location)) || needsApproval === undefined) return undefined;
  const at = location && locationLine(location.data);
  const { occurredOn, occurredTo } = incident;
  const [first, last] = occurredOn
    ? formatInstantDates(utcInstant(occurredOn), utcInstant(occurredTo ?? occurredOn), zone)
    : [];
  const on = first && (last ? `from ${first} to ${last}` : `on ${first}`);
  const arrested = arrestedOf(persons.data).length;
  return (
    [
      [at && `At ${at}`, on && (at ? on : `${on.charAt(0).toUpperCase()}${on.slice(1)}`)].filter(Boolean).join(' '),
      arrested > 0 && `${arrested === 1 ? 'One person' : `${arrested} people`} arrested`,
      needsApproval && reviewWords[incident.reviewStatus],
    ]
      .filter(Boolean)
      .map((words) => `${words}.`)
      .join(' ') || undefined
  );
}

export function incidentSummary(
  incident: Incident,
  sources: IncidentSources,
  reader: SummaryReader,
  { zone, clock, needsApproval }: { zone: string; clock: string; needsApproval: boolean | undefined },
): IncidentSummary {
  return {
    headline: headlineOf(incident, sources),
    sentence: sentenceOf(incident, sources, zone, needsApproval),
    cells: [
      whoCell(incident, sources, reader),
      whatCell(incident, sources),
      whenCell(incident, zone, clock),
      whereCell(sources.location, incident.areas),
    ].filter((cell): cell is SummaryCell => cell !== undefined),
  };
}
