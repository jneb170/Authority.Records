import {
  incidentFormSchema,
  occurredOnIso,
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
});
