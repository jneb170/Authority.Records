// A time entered on a section that keeps the record's clock (an arrest's custody, an incident's family violence section):
// what is stored comes as its wall-clock time with the instant beside it, and goes back as a wall-clock time with the
// answer to "which one?" for a time that happened twice. A time sent back as it was read stays the same instant.
import type { AgencySettings } from '../api/agency';
import type { components } from '../api/schema.gen';
import { toWallInput } from './wallClock';
import { resolveLocal, toLocalInput, utcInstant } from './zonedTime';

type StoredTime = Pick<components['schemas']['CustodyTimeDto'], 'at' | 'atUtc'>;
type SentTime = components['schemas']['CustodyTimeRequest'];
type Modes = Partial<Pick<AgencySettings, 'ambiguousLocalTime' | 'nonexistentLocalTime'>>;

/** Which of the two, for a time the clocks repeated. */
export type WhichTime = 'earlier' | 'later';

/** AmbiguousTimeChoice, as the API sends it (its numbers): 1 the first pass (daylight time), 0 the second (standard). */
export const AmbiguousChoice = { daylight: 1, standard: 0 } as const;

export const whichTimeOptions = [
  { id: 'earlier', label: 'The first one (daylight time)' },
  { id: 'later', label: 'The second one (standard time)' },
];

export const happenedTwice = (value: string, zone: string) => resolveLocal(value, zone)?.kind === 'ambiguous';
export const asksWhich = (modes: Modes) => (modes.ambiguousLocalTime ?? 'Ask') === 'Ask';

/** Which of the two times a stored one is; undefined for a time that happened once. */
export function storedWhich(stored: StoredTime | null | undefined, zone: string): WhichTime | undefined {
  const read = stored && resolveLocal(toWallInput(stored.at), zone);
  if (!read || read.kind !== 'ambiguous') return undefined;
  return utcInstant(stored.atUtc) >= read.later.instant ? 'later' : 'earlier';
}

/** What is wrong with a time typed, before anything is sent: the time itself, or which of the two it is. */
export function timeIssue(
  value: string,
  which: WhichTime | undefined,
  zone: string,
  modes: Modes,
): { time?: string; which?: string } {
  const read = resolveLocal(value, zone);
  if (!read) return { time: 'Enter a date and time.' };
  if (read.kind === 'nonexistent' && (modes.nonexistentLocalTime ?? 'Reject') === 'Reject')
    return {
      time: `That time does not exist in ${zone}: the clocks went forward. Did you mean ${toLocalInput(read.shifted.instant, zone).replace('T', ' ')}?`,
    };
  if (read.kind === 'ambiguous' && asksWhich(modes) && !which)
    return { which: 'Choose which of the two times you mean.' };
  return {};
}

/** The time as a save sends it: one that is as it was read goes back as it was read. */
export function timeToSend(
  value: string,
  which: WhichTime | undefined,
  stored: StoredTime | null | undefined,
  zone: string,
): SentTime {
  if (stored && value === toWallInput(stored.at) && which === storedWhich(stored, zone))
    return { at: stored.at, choice: null };
  const chosen = happenedTwice(value, zone) ? which : undefined;
  return {
    at: `${value}:00`,
    choice: chosen ? (chosen === 'later' ? AmbiguousChoice.standard : AmbiguousChoice.daylight) : null,
  };
}
