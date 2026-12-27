// What the Recent panel says of a record and how it groups the list (roadmap 5.1). Pure, so it is tested without a screen.
import { formatClockTime, formatInstantDate, toLocalInput, utcInstant } from '../../time/zonedTime';
import { statusText } from '../pins/api';
import { sameRecord, type RecentRecord, type RecentRecords } from './api';

export const recentFilters = [
  { id: 'all', label: 'All' },
  { id: 'reports', label: 'Reports', types: ['Incident', 'Arrest', 'Citation', 'Case', 'Warrant'] },
  { id: 'people', label: 'People', types: ['Name'] },
  { id: 'places', label: 'Places', types: ['Location'] },
  { id: 'vehicles', label: 'Vehicles', types: ['Vehicle'] },
] as const satisfies readonly { id: string; label: string; types?: readonly string[] }[];

export type RecentFilter = (typeof recentFilters)[number]['id'];

const kinds: Record<string, string> = {
  Incident: 'Report',
  Arrest: 'Arrest',
  Citation: 'Citation',
  Case: 'Case',
  Warrant: 'Warrant',
  Name: 'Person',
  Location: 'Place',
  PropertyItem: 'Property',
  Vehicle: 'Vehicle',
};

/** The record's first line: what it is called, with its type where that is a number. */
export function recentTitle(item: RecentRecord): string {
  const byNumber: readonly string[] = recentFilters[1].types;
  return byNumber.includes(item.recordType) ? `${item.recordType} ${item.identifier}` : item.identifier;
}

/** What a form calls the record once it has it: a person with the middle name, as the name search writes them. */
export const recentLabel = (item: RecentRecord): string => item.fullName ?? recentTitle(item);

/** The second line: the kind of record, and what tells it from others of its kind or, for a report, where it stands. */
export function recentDetail(item: RecentRecord): string {
  const kind = item.nameType === 'Business' ? 'Business' : (kinds[item.recordType] ?? item.recordType);
  const more = item.detail ?? (item.status ? statusText(item.status) : undefined);
  return more ? `${kind} · ${more}` : kind;
}

interface Zone {
  timeZone: string;
  clock: string;
}

const dayOf = (instant: number, { timeZone }: Zone) => toLocalInput(instant, timeZone).slice(0, 10);
const timeOf = (instant: number, { timeZone, clock }: Zone) =>
  formatClockTime(instant, timeZone, clock).replace(/ \S+$/, '');
const dateOf = (instant: number, { timeZone }: Zone) => formatInstantDate(instant, timeZone).replace(/, \d+$/, '');

/** When the user last had the record, where nothing else says the day: the time for today, else the date. */
export function recentWhen(item: Pick<RecentRecord, 'lastAtUtc'>, zone: Zone, now: number = Date.now()): string {
  if (!item.lastAtUtc) return '';
  const at = utcInstant(item.lastAtUtc);
  return dayOf(at, zone) === dayOf(now, zone) ? timeOf(at, zone) : dateOf(at, zone);
}

export interface RecentGroup {
  label: string;
  rows: readonly { item: RecentRecord; when: string }[];
}

/**
 * The list under its headings: the pinned records first, whenever they were opened, then the rest by the agency's own day,
 * the latest first as the server gives them. A row says its time today and yesterday, and its date before that.
 */
export function recentGroups(
  list: Pick<RecentRecords, 'items' | 'pinnedItems'>,
  filter: RecentFilter,
  zone: Zone,
  now: number = Date.now(),
): RecentGroup[] {
  const chosen = recentFilters.find((f) => f.id === filter);
  const types: readonly string[] | undefined = chosen && 'types' in chosen ? chosen.types : undefined;
  const wanted = (item: RecentRecord) => !types || types.includes(item.recordType);
  const today = dayOf(now, zone);
  const yesterday = new Date(Date.parse(`${today}T00:00Z`) - 86_400_000).toISOString().slice(0, 10);

  const groups: { label: string; rows: { item: RecentRecord; when: string }[] }[] = [];
  const add = (label: string, item: RecentRecord, when: string) => {
    const last = groups.at(-1);
    if (last?.label === label) last.rows.push({ item, when });
    else groups.push({ label, rows: [{ item, when }] });
  };
  for (const item of list.pinnedItems.filter(wanted)) add('Pinned', item, recentWhen(item, zone, now));
  for (const item of list.items.filter(wanted)) {
    if (!item.lastAtUtc || list.pinnedItems.some(sameRecord(item))) continue;
    const at = utcInstant(item.lastAtUtc);
    const day = dayOf(at, zone);
    // A clock ahead of this one is still today.
    if (day >= today) add('Today', item, timeOf(at, zone));
    else if (day === yesterday) add(`Yesterday, ${dateOf(at, zone)}`, item, timeOf(at, zone));
    else add('Earlier', item, dateOf(at, zone));
  }
  return groups;
}

/** The zone the times are in, as its abbreviation now: "CST". */
export const zoneName = (timeZone: string, now: number = Date.now()) =>
  formatClockTime(now, timeZone, '24h').split(' ').at(-1) ?? '';
