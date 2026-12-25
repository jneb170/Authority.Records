// The clocks of an arrested person's custody (arrest to court PR 4), as sentences. The server works them out when the
// record is read (ArrestCustodyClocks); between reads this counts on with the browser's own clock, so a page left open
// turns amber and red at the right minute without asking the server again: a timer that called the API would keep an
// idle session alive. Which limit applies, and its law, are the server's to say: without them only the hours are shown.
import type { components } from '../../api/schema.gen';
import { utcInstant } from '../../time/zonedTime';
import { formatWallClock, formatWallDate } from './wallClock';

export type ArrestClock = components['schemas']['ArrestClockDto'];

export type ClockState = 'waiting' | 'running' | 'due' | 'past' | 'met' | 'metLate';

export interface ClockLine {
  kind: string;
  state: ClockState;
  /** What the color says, in words, before the sentence; none while there is time. */
  flag: string | undefined;
  text: string;
  law: string | undefined;
  note: string | undefined;
}

const minute = 60_000;

/** "31 hours", "1 hour 20 minutes", "20 minutes": whole hours from two on, always rounded down. */
export function duration(ms: number): string {
  const minutes = Math.floor(Math.max(0, ms) / minute);
  if (minutes < 1) return 'less than a minute';
  const hours = Math.floor(minutes / 60);
  const of = (n: number, unit: string) => `${n} ${unit}${n === 1 ? '' : 's'}`;
  if (hours >= 2) return of(hours, 'hour');
  const rest = minutes % 60;
  return [hours > 0 && of(hours, 'hour'), rest > 0 && of(rest, 'minute')].filter(Boolean).join(' ');
}

/** "3 days", "1 day": whole days, rounded down. */
function days(ms: number): string {
  const n = Math.floor(ms / (24 * 60 * minute));
  return n < 1 ? 'less than a day' : `${n} day${n === 1 ? '' : 's'}`;
}

const order: readonly ClockState[] = ['running', 'due', 'past'];

/**
 * How the clock stands at `now`. At the limit is in time and a moment after is past, as the server has it. It never goes
 * back from what the server said, so a computer whose clock is slow does not call off a limit that has passed.
 */
export function stateAt(clock: ArrestClock, now: number): ClockState {
  const read = clock.state as ClockState;
  if (!order.includes(read)) return read;
  const due = clock.dueAt ? utcInstant(clock.dueAt.atUtc) : undefined;
  const warn = clock.warnAt ? utcInstant(clock.warnAt.atUtc) : undefined;
  const here: ClockState =
    due !== undefined && now > due ? 'past' : warn !== undefined && now >= warn ? 'due' : 'running';
  return order.indexOf(here) > order.indexOf(read) ? here : read;
}

/** Whether time still changes what the clocks say. */
export const anyRuns = (clocks: readonly ArrestClock[]) => clocks.some((c) => order.includes(c.state as ClockState));

/** What the sentences need to know beside the clocks: from when a juvenile's processing office is counted. */
export interface ClockContext {
  /** Nobody has said where the juvenile went, or when they were brought to the office: it counts from the arrest. */
  officeFrom?: 'unanswered' | 'noArrival' | undefined;
}

/** The clocks as they are shown: one that was met in time is gone. */
export function clockLines(
  clocks: readonly ArrestClock[],
  now: number,
  timeDisplayFormat: string,
  context: ClockContext = {},
): ClockLine[] {
  return clocks.flatMap((clock) => {
    const line = lineOf(clock, now, timeDisplayFormat, context);
    return line ? [line] : [];
  });
}

/** The states from the one that presses most: what is past its limit first, what is over last. */
const pressing: readonly ClockState[] = ['past', 'due', 'running', 'waiting', 'metLate'];

/** The hours a parent is told within are the agency's own, no limit of the law's (parentLine). */
const isOwnReminder = (clock: ArrestClock) => clock.kind === 'parent-told';

/**
 * The one line to read first, for the record's header (roadmap 4.13): within a state, the clock that is due first. Past
 * them all, the agency's own reminder comes last: its few hours always end first, and would hide a limit that has passed.
 */
export function mostPressingLine(
  clocks: readonly ArrestClock[],
  now: number,
  timeDisplayFormat: string,
  context: ClockContext = {},
): ClockLine | undefined {
  const rank = (clock: ArrestClock) => pressing.indexOf(stateAt(clock, now));
  const due = (clock: ArrestClock) => instantOf(clock.dueAt) ?? Number.MAX_SAFE_INTEGER;
  const reminder = (clock: ArrestClock) => Number(stateAt(clock, now) === 'past' && isOwnReminder(clock));
  const sorted = [...clocks].sort((a, b) => rank(a) - rank(b) || reminder(a) - reminder(b) || due(a) - due(b));
  return clockLines(sorted, now, timeDisplayFormat, context)[0];
}

const dayStartNote = 'The time of the arrest is not known, so this counts from the start of its day.';
const officeNotes = {
  unanswered:
    'Where the juvenile went is not recorded, so this counts from the arrest as if they were at the processing office.',
  noArrival: 'When they were brought there is not recorded, so this counts from the arrest.',
};

type Say = (text: string, over?: Partial<ClockLine>) => ClockLine;

function lineOf(
  clock: ArrestClock,
  now: number,
  timeDisplayFormat: string,
  context: ClockContext,
): ClockLine | undefined {
  const state = stateAt(clock, now);
  if (state === 'met') return undefined;
  const line: Say = (text, over = {}) => ({
    kind: clock.kind,
    state,
    flag: undefined,
    text,
    law: clock.law ?? undefined,
    note: clock.fromDayStart && state !== 'waiting' && state !== 'metLate' ? dayStartNote : undefined,
    ...over,
  });
  switch (clock.kind) {
    case 'processing':
      return processingLine(clock, state, now, timeDisplayFormat, context, line);
    case 'parent-told':
      return parentLine(clock, state, now, line);
    case 'referral':
      return referralLine(clock, state, now, line);
    default:
      return adultLine(clock, state, now, timeDisplayFormat, line);
  }
}

const instantOf = (time: ArrestClock['dueAt']) => (time ? utcInstant(time.atUtc) : undefined);

/** Counted from the start of the arrest's day, the hours are the most it can have been. */
function goneBy(clock: ArrestClock, now: number): string | undefined {
  const started = instantOf(clock.startedAt);
  return started === undefined ? undefined : `${clock.fromDayStart ? 'up to ' : ''}${duration(now - started)}`;
}

/** How long a clock that was met late ran past its limit. */
function lateBy(clock: ArrestClock, say = duration): string | undefined {
  const [due, ended] = [instantOf(clock.dueAt), instantOf(clock.endedAt)];
  return due === undefined || ended === undefined ? undefined : say(ended - due);
}

/** A person held as an adult: the magistrate, and the release where none finds probable cause. */
function adultLine(clock: ArrestClock, state: ClockState, now: number, timeDisplayFormat: string, line: Say) {
  const release = clock.kind === 'release';
  if (state === 'waiting')
    return line(
      `The ${clock.limitHours}-hour limit to release the person, unless a magistrate finds probable cause, starts when the hospital lets them go.`,
    );
  if (state === 'metLate') {
    const late = lateBy(clock);
    const what = release
      ? 'Probable cause was found, or the person released,'
      : 'The person was seen by a magistrate, or released,';
    return line(`${what} ${late ? `${late} ` : ''}after the limit.`);
  }

  const gone = goneBy(clock, now);
  const since = gone && `${gone} since the arrest`;
  const due = instantOf(clock.dueAt);
  if (!clock.dueAt || due === undefined) return line(`Not seen by a magistrate yet${since ? `: ${since}` : ''}.`);

  const by = formatWallClock(clock.dueAt.at, clock.dueAt.zone, timeDisplayFormat);
  if (state === 'past') {
    const how = clock.fromDayStart && since ? since : `${duration(now - due)} ago`;
    return line(
      release
        ? `Release was due by ${by} (${how}), and no finding of probable cause is recorded.`
        : `A magistrate was due by ${by} (${how}).`,
      { flag: 'Past the limit' },
    );
  }
  const how = clock.fromDayStart && since ? since : `${duration(due - now)} left`;
  return line(
    release ? `Release by ${by}, unless a magistrate finds probable cause (${how}).` : `Magistrate by ${by} (${how}).`,
    { flag: state === 'due' ? 'Due soon' : undefined },
  );
}

/** A juvenile in the processing office, which they may only be kept in for a few hours. */
function processingLine(
  clock: ArrestClock,
  state: ClockState,
  now: number,
  timeDisplayFormat: string,
  { officeFrom }: ClockContext,
  line: Say,
) {
  if (state === 'metLate') {
    const late = lateBy(clock);
    return line(`The juvenile left the processing office ${late ? `${late} ` : ''}after the limit.`);
  }
  const note = [officeFrom && officeNotes[officeFrom], clock.fromDayStart && dayStartNote].filter(Boolean).join(' ');
  const gone = goneBy(clock, now);
  const due = instantOf(clock.dueAt);
  if (!clock.dueAt || due === undefined)
    return line(`In the juvenile processing office${gone ? `: ${gone}` : ''}.`, { note: note || undefined });
  const by = formatWallClock(clock.dueAt.at, clock.dueAt.zone, timeDisplayFormat);
  const counted = clock.fromDayStart && gone ? `${gone} there` : undefined;
  return state === 'past'
    ? line(`The juvenile was due out of the processing office by ${by} (${counted ?? `${duration(now - due)} ago`}).`, {
        flag: 'Past the limit',
        note: note || undefined,
      })
    : line(`Out of the juvenile processing office by ${by} (${counted ?? `${duration(due - now)} left`}).`, {
        flag: state === 'due' ? 'Due soon' : undefined,
        note: note || undefined,
      });
}

/** The law asks that a parent is told promptly and gives no hours: the hours are the agency's, and no limit of the law's. */
function parentLine(clock: ArrestClock, state: ClockState, now: number, line: Say) {
  const own = clock.limitHours
    ? `Your agency points this out after ${clock.limitHours} hour${clock.limitHours === 1 ? '' : 's'}.`
    : undefined;
  if (state === 'metLate') {
    const [started, ended] = [instantOf(clock.startedAt), instantOf(clock.endedAt)];
    const after =
      started === undefined || ended === undefined
        ? ''
        : ` ${clock.fromDayStart ? 'up to ' : ''}${duration(ended - started)} after the arrest`;
    return line(`A parent or guardian was told${after}.`, { note: own });
  }
  const gone = goneBy(clock, now);
  const since = gone ? `: ${gone} since the arrest` : '';
  const past = state === 'past';
  return line(`No parent or guardian is recorded as told${past ? '' : ' yet'}${since}.`, {
    flag: past ? 'Not told yet' : undefined,
    note: [past && own, clock.fromDayStart && dayStartNote].filter(Boolean).join(' ') || undefined,
  });
}

/** Counted in days: the limit is the last moment of its day, so the day itself is said. */
function referralLine(clock: ArrestClock, state: ClockState, now: number, line: Say) {
  if (state === 'metLate') {
    const late = lateBy(clock, days);
    return line(`The case was referred or handled ${late ? `${late} ` : ''}after the limit.`);
  }
  const due = instantOf(clock.dueAt);
  if (!clock.dueAt || due === undefined) return undefined;
  const by = formatWallDate(clock.dueAt.at);
  if (state === 'past')
    return line(
      `The case was due to be referred to juvenile court, or handled another way, by ${by} (${days(now - due)} ago).`,
      {
        flag: 'Past the limit',
        note: 'This is a reminder: nothing recorded here is deleted by itself.',
      },
    );
  const left = due - now < 24 * 60 * minute ? 'the last day' : `${days(due - now)} left`;
  return line(`Refer the case to juvenile court, or handle it another way, by ${by} (${left}).`, {
    flag: state === 'due' ? 'Due soon' : undefined,
    // The day of the arrest is known where its time is not.
    note: undefined,
  });
}
