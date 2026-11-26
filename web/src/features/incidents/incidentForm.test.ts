import { incidentFormSchema, occurredOnIso, type IncidentFormValues } from './incidentForm';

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
