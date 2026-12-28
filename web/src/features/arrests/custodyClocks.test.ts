// The clocks as sentences, at a fixed time: each limit just before, at and just after its edges.
import { anyRuns, clockLines, duration, stateAt, type ArrestClock } from './custodyClocks';
import {
  at,
  instant,
  magistrateClock,
  parentClock,
  processingClock,
  referralClock,
  releaseClock,
} from './custodyFixtures';

const one = (clock: ArrestClock, now: number) => clockLines([clock], now, '24h')[0];
const second = 1_000;

describe('a clock at its edges', () => {
  it.each([
    ['magistrate', magistrateClock(), '2026-11-22T02:00', '2026-11-22T08:00'],
    [
      'felony release',
      releaseClock({ limitHours: 48, warnAt: at('2026-11-22T02:00'), dueAt: at('2026-11-22T08:00') }),
      '2026-11-22T02:00',
      '2026-11-22T08:00',
    ],
    ['misdemeanor release', releaseClock(), '2026-11-21T02:00', '2026-11-21T08:00'],
  ])('%s: amber from the warning, red only after the limit', (_, clock, warn, due) => {
    expect(stateAt(clock, instant(warn) - second)).toBe('running');
    expect(stateAt(clock, instant(warn))).toBe('due');
    expect(stateAt(clock, instant(due) - second)).toBe('due');
    // At the limit is in time, as the server has it.
    expect(stateAt(clock, instant(due))).toBe('due');
    expect(stateAt(clock, instant(due) + second)).toBe('past');
  });

  it('never goes back from what the server said, so a slow computer does not call off a limit that has passed', () => {
    expect(stateAt(magistrateClock({ state: 'past' }), instant('2026-11-20T09:00'))).toBe('past');
    expect(stateAt(magistrateClock({ state: 'due' }), instant('2026-11-20T09:00'))).toBe('due');
  });

  it('leaves a limit that was met, or has not started, as it was read, whatever the time', () => {
    const late = instant('2026-12-20T08:00');
    for (const state of ['met', 'metLate', 'waiting']) expect(stateAt(magistrateClock({ state }), late)).toBe(state);
    expect(anyRuns([magistrateClock({ state: 'met' }), releaseClock({ state: 'waiting' })])).toBe(false);
    expect(anyRuns([magistrateClock({ state: 'met' }), releaseClock({ state: 'past' })])).toBe(true);
  });
});

describe('what a clock says', () => {
  it('says the color in words, the time, how long, and the law', () => {
    const clock = magistrateClock();
    expect(one(clock, instant('2026-11-20T09:00'))).toMatchObject({
      state: 'running',
      flag: undefined,
      text: 'Magistrate by Nov 22, 2026, 08:00 CST (47 hours left).',
      law: 'Code of Criminal Procedure, art. 15.17(a): 48 hours',
    });
    expect(one(clock, instant('2026-11-22T06:40'))).toMatchObject({
      flag: 'Due soon',
      text: 'Magistrate by Nov 22, 2026, 08:00 CST (1 hour 20 minutes left).',
    });
    expect(one(clock, instant('2026-11-23T15:30'))).toMatchObject({
      flag: 'Past the limit',
      text: 'A magistrate was due by Nov 22, 2026, 08:00 CST (31 hours ago).',
    });
  });

  it('says what the release limit waits for: a finding of probable cause', () => {
    expect(one(releaseClock(), instant('2026-11-21T07:00'))?.text).toBe(
      'Release by Nov 21, 2026, 08:00 CST, unless a magistrate finds probable cause (1 hour left).',
    );
    expect(one(releaseClock(), instant('2026-11-21T08:20'))?.text).toBe(
      'Release was due by Nov 21, 2026, 08:00 CST (20 minutes ago), and no finding of probable cause is recorded.',
    );
  });

  it('counts from the start of the day as "up to" when the time of the arrest is not known', () => {
    const line = one(
      magistrateClock({ fromDayStart: true, startedAt: at('2026-11-20T00:00'), dueAt: at('2026-11-22T00:00') }),
      instant('2026-11-21T07:00'),
    );
    expect(line?.text).toBe('Magistrate by Nov 22, 2026, 00:00 CST (up to 31 hours since the arrest).');
    expect(line?.note).toMatch(/counts from the start of its day/);
  });

  it('shows only the hours that have passed where the state has no limit on file: no due time, color or law', () => {
    const elsewhere = magistrateClock({ limitHours: null, dueAt: null, warnAt: null, law: null });
    for (const now of ['2026-11-21T15:00', '2026-12-01T08:00'])
      expect(one(elsewhere, instant(now))).toMatchObject({ state: 'running', flag: undefined, law: undefined });
    expect(one(elsewhere, instant('2026-11-21T15:00'))?.text).toBe(
      'Not seen by a magistrate yet: 31 hours since the arrest.',
    );
  });

  it('is gone once it was met in time; one met late stays, quietly', () => {
    const now = instant('2026-11-25T08:00');
    expect(clockLines([magistrateClock({ state: 'met', endedAt: at('2026-11-20T20:00') })], now, '24h')).toEqual([]);
    expect(one(magistrateClock({ state: 'metLate', endedAt: at('2026-11-22T11:00') }), now)).toMatchObject({
      flag: undefined,
      text: 'The person was seen by a magistrate, or released, 3 hours after the limit.',
    });
  });

  it('waits for the hospital', () => {
    const waiting = releaseClock({ state: 'waiting', startedAt: null, dueAt: null, warnAt: null });
    expect(one(waiting, instant('2026-11-25T08:00'))?.text).toMatch(/^The 24-hour limit .* starts when the hospital/);
  });

  it('rounds down, to the minute under two hours', () => {
    const minute = 60_000;
    expect([30_000, minute, 60 * minute, 61 * minute, 119 * minute, 120 * minute, 179 * minute].map(duration)).toEqual([
      'less than a minute',
      '1 minute',
      '1 hour',
      '1 hour 1 minute',
      '1 hour 59 minutes',
      '2 hours',
      '2 hours',
    ]);
    // A computer whose clock is behind never counts below nothing.
    expect(duration(-minute)).toBe('less than a minute');
  });
});

describe('a juvenile’s clocks', () => {
  it('says when the juvenile is due out of the processing office, and from when that is counted', () => {
    expect(one(processingClock(), instant('2026-11-20T10:30'))).toMatchObject({
      flag: undefined,
      text: 'Out of the juvenile processing office by Nov 20, 2026, 14:00 CST (3 hours left).',
      law: 'Family Code 52.025(d): 6 hours',
      note: undefined,
    });
    const late = clockLines([processingClock()], instant('2026-11-20T15:20'), '24h', { officeFrom: 'unanswered' })[0];
    expect(late).toMatchObject({
      state: 'past',
      flag: 'Past the limit',
      text: 'The juvenile was due out of the processing office by Nov 20, 2026, 14:00 CST (1 hour 20 minutes ago).',
    });
    expect(late?.note).toMatch(/^Where the juvenile went is not recorded, so this counts from the arrest/);
    const none = processingClock({ limitHours: null, dueAt: null, warnAt: null, law: null });
    expect(one(none, instant('2026-11-20T13:10'))?.text).toBe('In the juvenile processing office: 5 hours.');
    expect(
      one(processingClock({ state: 'metLate', endedAt: at('2026-11-20T16:00') }), instant('2026-11-21T13:10'))?.text,
    ).toBe('The juvenile left the processing office 2 hours after the limit.');
  });

  it('counts the time a parent was not told without calling the agency’s hours a limit', () => {
    expect(one(parentClock(), instant('2026-11-20T08:40'))).toMatchObject({
      flag: undefined,
      text: 'No parent or guardian is recorded as told yet: 40 minutes since the arrest.',
      note: undefined,
      law: 'Family Code 52.02(b): promptly',
    });
    const past = one(parentClock(), instant('2026-11-20T11:00'));
    expect(past).toMatchObject({
      flag: 'Not told yet',
      text: 'No parent or guardian is recorded as told: 3 hours since the arrest.',
      note: 'Your agency points this out after 2 hours.',
    });
    expect(past?.text).not.toMatch(/limit/);
    expect(
      one(parentClock({ state: 'metLate', endedAt: at('2026-11-20T12:00') }), instant('2026-11-21T12:00'))?.text,
    ).toBe('A parent or guardian was told 4 hours after the arrest.');
  });

  it('says the day by which the case is referred, kept until that day ends', () => {
    const text = (now: string) => one(referralClock(), instant(now))?.text;
    const by = 'Refer the case to juvenile court, or handle it another way, by Nov 30, 2026';
    expect(text('2026-11-20T09:00')).toBe(`${by} (10 days left).`);
    expect(one(referralClock(), instant('2026-11-27T00:00'))?.flag).toBe('Due soon');
    expect(text('2026-11-30T00:30')).toBe(`${by} (the last day).`);
    expect(one(referralClock(), instant('2026-12-02T09:00'))).toMatchObject({
      flag: 'Past the limit',
      text: 'The case was due to be referred to juvenile court, or handled another way, by Nov 30, 2026 (1 day ago).',
      note: 'This is a reminder: nothing recorded here is deleted by itself.',
    });
    expect(
      one(referralClock({ state: 'metLate', endedAt: at('2026-12-04T09:00') }), instant('2026-12-05T09:00'))?.text,
    ).toBe('The case was referred or handled 3 days after the limit.');
  });

  it('says when the time of the arrest is not known, but not of a limit in days', () => {
    const now = instant('2026-11-20T11:00');
    expect(one(processingClock({ fromDayStart: true }), now)).toMatchObject({
      text: expect.stringContaining('(up to 3 hours there)'),
      note: expect.stringContaining('start of its day'),
    });
    expect(one(parentClock({ fromDayStart: true }), now)?.text).toContain('up to 3 hours since the arrest');
    expect(one(referralClock({ fromDayStart: true }), now)?.note).toBeUndefined();
    const told = parentClock({ state: 'metLate', fromDayStart: true, endedAt: at('2026-11-20T12:00') });
    expect(one(told, now)?.text).toBe('A parent or guardian was told up to 4 hours after the arrest.');
  });
});
