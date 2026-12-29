import {
  incidentFormSchema,
  nowLocal,
  nowValues,
  occurredOnIso,
  timeOrderMessages,
  timeValues,
  toUpdateRequest,
  withLatest,
  type IncidentFormValues,
} from './incidentForm';
import type { Incident } from './api';

const zone = 'America/Chicago';
const base: IncidentFormValues = {
  incidentNum: '26-000001',
  cfsNum: '',
  localNum: '',
  description: '',
  occurredOn: '',
  occurredOnChoice: undefined,
  occurredTo: '',
  occurredToChoice: undefined,
  reportedOn: '',
  reportedOnChoice: undefined,
  locationId: null,
};
const modes = (ambiguousLocalTime: string, nonexistentLocalTime: string) => ({
  ambiguousLocalTime,
  nonexistentLocalTime,
});

describe('incident form', () => {
  it('requires the incident number and limits lengths to the columns', () => {
    const r = incidentFormSchema(zone, undefined).safeParse({ ...base, incidentNum: ' ', cfsNum: 'x'.repeat(31) });
    expect(r.success).toBe(false);
    expect(r.error?.issues.map((i) => i.path[0])).toEqual(['incidentNum', 'cfsNum']);
  });

  it('allows a long generated number, and the description the server allows on create and on a save', () => {
    const long = { ...base, incidentNum: 'N'.repeat(450), description: 'd'.repeat(501) };
    expect(incidentFormSchema(zone, undefined).safeParse(long).success).toBe(true);
    expect(incidentFormSchema(zone, undefined).safeParse({ ...long, incidentNum: 'N'.repeat(451) }).success).toBe(
      false,
    );
    const created = incidentFormSchema(zone, undefined, { mode: 'create' }).safeParse({ ...long, incidentNum: '' });
    expect(created.error?.issues.map((i) => i.path[0])).toEqual(['description']);
  });

  it('refuses a time in the skipped hour when the agency rejects them, and moves it forward when it shifts them', () => {
    const v = { ...base, occurredOn: '2026-03-08T02:30' };
    expect(incidentFormSchema(zone, modes('Ask', 'Reject')).safeParse(v).success).toBe(false);
    expect(incidentFormSchema(zone, modes('Ask', 'ShiftForward')).safeParse(v).success).toBe(true);
    expect(occurredOnIso(v, zone, modes('Ask', 'ShiftForward'))).toBe('2026-03-08T03:30:00-05:00');
  });

  it('asks which of a repeated hour is meant when the agency asks, and takes the setting otherwise', () => {
    const v = { ...base, occurredOn: '2026-11-01T01:30' };
    expect(incidentFormSchema(zone, modes('Ask', 'Reject')).safeParse(v).success).toBe(false);
    expect(occurredOnIso({ ...v, occurredOnChoice: 'later' }, zone, modes('Ask', 'Reject'))).toBe(
      '2026-11-01T01:30:00-06:00',
    );
    expect(occurredOnIso(v, zone, modes('AssumeDaylight', 'Reject'))).toBe('2026-11-01T01:30:00-05:00');
    expect(occurredOnIso(v, zone, modes('AssumeStandard', 'Reject'))).toBe('2026-11-01T01:30:00-06:00');
  });

  it('sends no time when the field is empty', () => {
    expect(occurredOnIso(base, zone, undefined)).toBeNull();
  });
});

describe('when it happened (post-MVP item 2)', () => {
  const schema = incidentFormSchema(zone, modes('Ask', 'Reject'));
  const issues = (v: Partial<IncidentFormValues>) =>
    schema.safeParse({ ...base, ...v }).error?.issues.map((i) => [i.path[0], i.message]) ?? [];

  it('accepts a span and a report time in order, and the same minute for all three', () => {
    expect(
      issues({ occurredOn: '2026-11-26T02:00', occurredTo: '2026-11-26T06:30', reportedOn: '2026-11-26T06:40' }),
    ).toEqual([]);
    expect(
      issues({ occurredOn: '2026-11-26T02:00', occurredTo: '2026-11-26T02:00', reportedOn: '2026-11-26T02:00' }),
    ).toEqual([]);
  });

  it('refuses an end with no start, an end before the start and a report before the start, as the server words it', () => {
    expect(issues({ occurredTo: '2026-11-26T06:30' })).toEqual([['occurredTo', timeOrderMessages.toNeedsStart]]);
    expect(issues({ occurredOn: '2026-11-26T06:30', occurredTo: '2026-11-26T02:00' })).toEqual([
      ['occurredTo', timeOrderMessages.toBeforeStart],
    ]);
    expect(issues({ occurredOn: '2026-11-26T06:30', reportedOn: '2026-11-26T06:29' })).toEqual([
      ['reportedOn', timeOrderMessages.reportedBeforeStart],
    ]);
  });

  it('names the two occurred times as the page names them', () => {
    const named = incidentFormSchema(zone, modes('Ask', 'Reject'), {
      mode: 'create',
      whenLabels: { occurredOn: 'Last seen fine', occurredTo: 'Found' },
    });
    const says = (v: Partial<typeof base>) =>
      named.safeParse({ ...base, ...v }).error?.issues.map((i) => i.message) ?? [];
    expect(says({ occurredTo: '2026-11-26T06:30' })).toEqual(['Enter “Last seen fine” before “Found”.']);
    expect(says({ occurredOn: '2026-11-26T06:30', occurredTo: '2026-11-26T02:00' })).toEqual([
      "“Found” can't be before “Last seen fine”.",
    ]);
    expect(says({ occurredOn: '2026-11-26T06:30', reportedOn: '2026-11-26T06:29' })).toEqual([
      "Reported on can't be before “Last seen fine”.",
    ]);
  });

  it("leaves a time just ahead of this device's clock to the server, whose clock a stored time came from", () => {
    // This device reads 26 November 2026, 14:00 in Chicago (20:00 UTC).
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(Date.UTC(2026, 10, 26, 20, 0));
    try {
      expect(issues({ reportedOn: '2026-11-26T14:02' })).toEqual([]);
      expect(issues({ reportedOn: '2026-11-26T14:10' })).toEqual([['reportedOn', timeOrderMessages.reportedInFuture]]);
    } finally {
      vi.useRealTimers();
    }
  });

  it('refuses an end or a report time in the future', () => {
    expect(issues({ occurredOn: '2026-11-26T02:00', occurredTo: '2099-01-01T00:00' })).toEqual([
      ['occurredTo', timeOrderMessages.toInFuture],
    ]);
    expect(issues({ reportedOn: '2099-01-01T00:00' })).toEqual([['reportedOn', timeOrderMessages.reportedInFuture]]);
  });

  it('asks which of a repeated hour is meant for each time on its own', () => {
    expect(
      issues({ occurredOn: '2026-11-01T00:30', occurredTo: '2026-11-01T01:30', reportedOn: '2026-11-01T03:00' }),
    ).toEqual([['occurredToChoice', 'Choose which of the two times you mean.']]);
    expect(issues({ reportedOn: '2026-11-01T01:30' })).toEqual([
      ['reportedOnChoice', 'Choose which of the two times you mean.'],
    ]);
  });

  it("starts a new report's Reported on at the minute on the agency's clock", () => {
    // 26 November 2026, 20:05:42 UTC is 14:05 in Chicago (standard time).
    expect(nowLocal(zone, Date.UTC(2026, 10, 26, 20, 5, 42))).toBe('2026-11-26T14:05');
  });

  it('starts Reported on in a repeated hour as the one it is, so the officer is not asked about it', () => {
    // 1 November 2026, 07:30:20 UTC is 01:30 in Chicago the second time (standard time).
    expect(nowValues(zone, Date.UTC(2026, 10, 1, 7, 30, 20))).toEqual({
      reportedOn: '2026-11-01T01:30',
      reportedOnChoice: 'later',
    });
    expect(nowValues(zone, Date.UTC(2026, 10, 26, 20, 5, 42))).toEqual({
      reportedOn: '2026-11-26T14:05',
      reportedOnChoice: undefined,
    });
  });

  it('opens the stored times on the agency clock, with which of a repeated hour each one is', () => {
    const incident = {
      occurredOn: '2026-11-01T06:30:00Z',
      occurredTo: '2026-11-01T07:30:00Z',
      reportedOn: '2026-11-01T14:00:00Z',
    } as Incident;
    expect(timeValues(incident, zone)).toEqual({
      occurredOn: '2026-11-01T01:30',
      occurredOnChoice: 'earlier',
      occurredTo: '2026-11-01T01:30',
      occurredToChoice: 'later',
      reportedOn: '2026-11-01T08:00',
      reportedOnChoice: undefined,
    });
  });

  it('sends untouched times exactly as stored, edited ones as typed, and a cleared end as none', () => {
    const incident = {
      id: 'i',
      occurredOn: '2026-11-26T08:00:17Z',
      occurredTo: '2026-11-26T12:30:00Z',
      reportedOn: '2026-11-26T12:40:59Z',
      locationId: null,
      details: {},
    } as unknown as Incident;
    const loaded = { ...base, ...timeValues(incident, zone) };
    expect(toUpdateRequest(loaded, incident, zone, undefined, loaded).when).toEqual({
      occurredTo: '2026-11-26T12:30:00.000Z',
      reportedOn: '2026-11-26T12:40:59.000Z',
    });
    const edited = { ...loaded, occurredTo: '', reportedOn: '2026-11-26T06:45' };
    const body = toUpdateRequest(edited, incident, zone, undefined, loaded);
    expect(body.occurredOn).toBe('2026-11-26T08:00:17.000Z');
    expect(body.when).toEqual({ occurredTo: null, reportedOn: '2026-11-26T06:45:00-06:00' });
  });
});

describe('a save after the lock lapsed and was taken again', () => {
  // User A loaded the report and edited the description; A's lock lapsed with that edit on screen. User B then saved
  // a new CFS number. A presses Modify again and saves: B's CFS number must stay.
  const loadedByA: IncidentFormValues = { ...base, cfsNum: 'CFS-1', description: 'Original' };
  const onScreen: IncidentFormValues = { ...loadedByA, description: 'Edited by A' };
  const afterB: IncidentFormValues = { ...loadedByA, cfsNum: 'CFS-2 (B)' };
  const incident = { id: 'i', occurredOn: null, locationId: null, details: {} } as unknown as Incident;

  it('sends the fields A did not touch as the newest read has them', () => {
    const sent = withLatest(onScreen, afterB, { description: true });
    expect(sent).toEqual({ ...afterB, description: 'Edited by A' });
    const body = toUpdateRequest(sent, incident, zone, undefined, afterB);
    expect(body.cfsNum).toBe('CFS-2 (B)');
    expect(body.description).toBe('Edited by A');
  });

  it('sends what A did edit, even where B changed it too (the last save wins, as on the classic page)', () => {
    const sent = withLatest({ ...onScreen, cfsNum: 'CFS-3 (A)' }, afterB, { description: true, cfsNum: true });
    expect(sent.cfsNum).toBe('CFS-3 (A)');
  });

  it('keeps the time and its occurrence choice together', () => {
    const latest = { ...base, occurredOn: '2026-11-01T01:30', occurredOnChoice: 'later' as const };
    expect(
      withLatest({ ...base, occurredOn: '2026-11-01T01:30', occurredOnChoice: 'earlier' }, latest, {
        occurredOnChoice: true,
      }),
    ).toMatchObject({ occurredOn: '2026-11-01T01:30', occurredOnChoice: 'earlier' });
    expect(withLatest({ ...base, occurredOn: '2026-10-01T09:00' }, latest, {})).toMatchObject(latest);
  });

  it('keeps each of the other times with its own choice, apart from the rest', () => {
    const latest = { ...base, occurredTo: '2026-11-01T01:30', occurredToChoice: 'later' as const, reportedOn: 'B' };
    const sent = withLatest(
      { ...base, occurredTo: '2026-11-01T01:30', occurredToChoice: 'earlier', reportedOn: 'A' },
      latest,
      { occurredToChoice: true },
    );
    expect(sent).toMatchObject({ occurredTo: '2026-11-01T01:30', occurredToChoice: 'earlier', reportedOn: 'B' });
  });
});
