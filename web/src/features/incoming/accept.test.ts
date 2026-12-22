import { acceptRequest, isDirty, problemsOf, startingForm, theirPlace, type AcceptForm } from './accept';
import { aChange, aNewReport } from './testSuggestion';

const zone = { timeZoneId: 'America/Chicago', ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } as const;
const start = (s: Parameters<typeof startingForm>[0], change: Partial<AcceptForm> = {}): AcceptForm => ({
  ...startingForm(s, zone.timeZoneId),
  ...change,
});

describe('a new report', () => {
  it('sends no value of its own when everything is taken as dispatch sent it', () => {
    const s = aNewReport();
    const form = start(s);
    expect(problemsOf(s, form, zone)).toEqual({});
    // Not the time either: the server keeps its seconds.
    expect(acceptRequest(s, form, zone)).toEqual({ revision: 1 });
  });

  it('starts its own values from dispatch’s, and sends only those that differ', () => {
    const s = aNewReport();
    const form = start(s, {
      callNumber: { whose: 'own', own: ' 26-1001 ' },
      reportedOn: { whose: 'own', own: '2026-12-20T14:30', ownTwice: undefined },
    });
    expect(startingForm(s, zone.timeZoneId).reportedOn.own).toBe('2026-12-20T14:05');
    expect(acceptRequest(s, form, zone).values).toEqual({ reportedOn: '2026-12-20T14:30:00-06:00' });
  });

  it('sends the place the reviewer picked, and asks for one that was begun but not chosen', () => {
    const s = aNewReport();
    expect(acceptRequest(s, start(s, { place: { kind: 'suggested', locationId: 'p' } }), zone).values).toEqual({
      locationId: 'p',
    });
    expect(problemsOf(s, start(s, { place: { kind: 'other', locationId: null } }), zone).place).toMatch(
      /Find the place/,
    );
  });

  it('refuses a blank number, a time that does not exist and one that happens twice', () => {
    const s = aNewReport();
    const number = (own: string) => problemsOf(s, start(s, { callNumber: { whose: 'own', own } }), zone).callNumber;
    const time = (own: string, ownTwice?: 'earlier') =>
      problemsOf(s, start(s, { reportedOn: { whose: 'own', own, ownTwice } }), zone).reportedOn;
    expect(number('  ')).toMatch(/Enter/);
    expect(number('9'.repeat(31))).toMatch(/30/);
    expect(time('')).toMatch(/Enter/);
    expect(time('2026-03-08T02:30')).toMatch(/does not exist/);
    expect(time('2026-11-01T01:30')).toMatch(/which of the two/);
    expect(time('2026-11-01T01:30', 'earlier')).toBeUndefined();
  });
});

describe('a change to a report', () => {
  it('needs the place chosen or kept before it is sent', () => {
    const s = aChange();
    expect(problemsOf(s, start(s), zone)).toEqual({ place: 'Choose the place, or keep the report’s.' });
  });

  it('sends the version read, keepPlace for a place kept, and nothing about a field it does not change', () => {
    const s = aChange();
    expect(acceptRequest(s, start(s, { place: { kind: 'keep' } }), zone)).toEqual({
      revision: 1,
      expectedVersion: 'v7',
      values: { keepPlace: true },
    });
  });

  it('sends the report’s own value for a field it keeps', () => {
    const s = aChange();
    const form = start(s, {
      reportedOn: { whose: 'ours', own: '', ownTwice: undefined },
      place: { kind: 'suggested', locationId: 'place2' },
    });
    expect(problemsOf(s, form, zone)).toEqual({});
    expect(acceptRequest(s, form, zone).values).toEqual({ reportedOn: '2026-12-20T20:05:00Z', locationId: 'place2' });
  });

  it('says to reject one that would change nothing', () => {
    const s = aChange();
    const kept = start(s, {
      reportedOn: { whose: 'ours', own: '', ownTwice: undefined },
      place: { kind: 'keep' },
    });
    expect(problemsOf(s, kept, zone).form).toMatch(/Reject/);
    // The report's own place picked by hand is no change either.
    expect(problemsOf(s, { ...kept, place: { kind: 'other', locationId: 'place1' } }, zone).form).toMatch(/Reject/);
    expect(problemsOf(s, { ...kept, place: { kind: 'other', locationId: 'place9' } }, zone).form).toBeUndefined();
  });
});

it('puts dispatch’s place on one line, now and before', () => {
  expect(theirPlace(aNewReport())).toBe('100 Main St, Plano');
  expect(theirPlace(aChange(), 'earlier')).toBe('100 Main St');
  expect(theirPlace(aNewReport({ values: [] }))).toBeUndefined();
});

it('knows a form as it started from one with a choice made', () => {
  const s = aChange();
  expect(isDirty(start(s), start(s))).toBe(false);
  expect(isDirty(start(s, { place: { kind: 'keep' } }), start(s))).toBe(true);
});
