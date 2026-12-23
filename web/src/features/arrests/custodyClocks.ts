// The clocks of an arrested person's custody (arrest to court PR 4), as sentences. The server works them out when the
// record is read (ArrestCustodyClocks); between reads this counts on with the browser's own clock, so a page left open
// turns amber and red at the right minute without asking the server again: a timer that called the API would keep an
// idle session alive. Which limit applies, and its law, are the server's to say: without them only the hours are shown.
import type { components } from '../../api/schema.gen';
import { utcInstant } from '../../time/zonedTime';
import { formatWallClock } from './wallClock';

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

/** The clocks as they are shown: one that was met in time is gone. */
export function clockLines(clocks: readonly ArrestClock[], now: number, timeDisplayFormat: string): ClockLine[] {
  return clocks.flatMap((clock) => {
    const line = lineOf(clock, now, timeDisplayFormat);
    return line ? [line] : [];
  });
}

function lineOf(clock: ArrestClock, now: number, timeDisplayFormat: string): ClockLine | undefined {
  const state = stateAt(clock, now);
  const release = clock.kind === 'release';
  const line = (text: string, over: Partial<ClockLine> = {}): ClockLine => ({
    kind: clock.kind,
    state,
    flag: undefined,
    text,
    law: clock.law ?? undefined,
    note: undefined,
    ...over,
  });
  if (state === 'met') return undefined;
  if (state === 'waiting')
    return line(
      `The ${clock.limitHours}-hour limit to release the person, unless a magistrate finds probable cause, starts when the hospital lets them go.`,
    );

  const due = clock.dueAt ? utcInstant(clock.dueAt.atUtc) : undefined;
  if (state === 'metLate') {
    const late = clock.endedAt && due !== undefined ? duration(utcInstant(clock.endedAt.atUtc) - due) : undefined;
    const what = release
      ? 'Probable cause was found, or the person released,'
      : 'The person was seen by a magistrate, or released,';
    return line(`${what} ${late ? `${late} ` : ''}after the limit.`);
  }

  const elapsed = clock.startedAt ? duration(now - utcInstant(clock.startedAt.atUtc)) : undefined;
  // Counted from the start of the arrest's day, the hours are the most it can have been.
  const since = elapsed && `${clock.fromDayStart ? 'up to ' : ''}${elapsed} since the arrest`;
  const note = clock.fromDayStart
    ? 'The time of the arrest is not known, so this counts from the start of its day.'
    : undefined;
  if (!clock.dueAt || due === undefined)
    return line(`Not seen by a magistrate yet${since ? `: ${since}` : ''}.`, { note });

  const by = formatWallClock(clock.dueAt.at, clock.dueAt.zone, timeDisplayFormat);
  if (state === 'past') {
    const how = clock.fromDayStart && since ? since : `${duration(now - due)} ago`;
    return line(
      release
        ? `Release was due by ${by} (${how}), and no finding of probable cause is recorded.`
        : `A magistrate was due by ${by} (${how}).`,
      { flag: 'Past the limit', note },
    );
  }
  const how = clock.fromDayStart && since ? since : `${duration(due - now)} left`;
  return line(
    release ? `Release by ${by}, unless a magistrate finds probable cause (${how}).` : `Magistrate by ${by} (${how}).`,
    { flag: state === 'due' ? 'Due soon' : undefined, note },
  );
}
