import { ApiProblem } from '../../api/problems';
import type { Charge, Incident } from './api';
import { needsFollowUpSave, startReport, toCreateRequest, type StartReportValues } from './createIncident';

const zone = 'America/Chicago';
const modes = { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' };

const values = (over: Partial<StartReportValues> = {}): StartReportValues => ({
  incidentNum: '',
  cfsNum: 'C-1',
  localNum: '',
  description: 'Shoplifting',
  occurredOn: '',
  occurredOnChoice: undefined,
  occurredTo: '',
  occurredToChoice: undefined,
  reportedOn: '',
  reportedOnChoice: undefined,
  locationId: null,
  charges: [],
  ...over,
});

const created = {
  id: 'b7a2c1d0-0000-4000-8000-000000000001',
  recordNumber: 42,
  version: 'f0000000-0000-4000-8000-00000000000a',
  details: { incidentNum: '26-000042', cfsNum: 'C-1', localNum: '', description: 'Shoplifting' },
} as Incident;

const charge = { id: 'c0000000-0000-4000-8000-000000000009', offenseName: 'Theft' } as Charge;

function client(save?: () => Promise<Incident | undefined>) {
  return {
    create: vi.fn(async () => created),
    save: vi.fn(save ?? (async () => ({ ...created, locationId: 'loc' }) as Incident)),
  };
}

describe('start a report', () => {
  it('sends a blank number as null, so the agency generates one', () => {
    expect(toCreateRequest(values(), zone, modes).incidentNum).toBeNull();
    expect(toCreateRequest(values({ incidentNum: ' 26-9 ' }), zone, modes).incidentNum).toBe('26-9');
  });

  it('sends Reported on with its offset, and none when it was cleared (the server then takes the minute it creates)', () => {
    expect(toCreateRequest(values({ reportedOn: '2026-11-26T14:05' }), zone, modes).reportedOn).toBe(
      '2026-11-26T14:05:00-06:00',
    );
    expect(toCreateRequest(values(), zone, modes).reportedOn).toBeNull();
    // A repeated hour takes the answer given for that time.
    expect(
      toCreateRequest(values({ reportedOn: '2026-11-01T01:30', reportedOnChoice: 'later' }), zone, modes).reportedOn,
    ).toBe('2026-11-01T01:30:00-06:00');
  });

  it('does not save again for Reported on alone: the create stores it', () => {
    expect(needsFollowUpSave(values({ reportedOn: '2026-11-26T14:05' }))).toBe(false);
  });

  it('saves the span after the create, and sends the report time back as the create stored it', async () => {
    const stored = { ...created, reportedOn: '2026-11-26T20:05:00Z' } as Incident;
    const c = { create: vi.fn(async () => stored), save: vi.fn(async () => stored) };
    const v = values({
      occurredOn: '2026-11-26T02:00',
      occurredTo: '2026-11-26T06:30',
      reportedOn: '2026-11-26T14:05',
    });
    expect(needsFollowUpSave(v)).toBe(true);
    await startReport(v, zone, modes, c);
    expect(c.save).toHaveBeenCalledWith(
      created.id,
      expect.objectContaining({
        occurredOn: '2026-11-26T02:00:00-06:00',
        when: { occurredTo: '2026-11-26T06:30:00-06:00', reportedOn: '2026-11-26T20:05:00.000Z' },
      }),
    );
  });

  it('creates only, when nothing beyond the numbers and description was entered', async () => {
    const c = client();
    const outcome = await startReport(values(), zone, modes, c);
    expect(outcome).toEqual({ kind: 'created', incident: created });
    expect(c.save).not.toHaveBeenCalled();
  });

  it('saves time, place and charges after the create, with the number the server generated', async () => {
    const c = client();
    const v = values({ occurredOn: '2026-11-26T14:30', locationId: 'loc', charges: [charge] });
    expect(needsFollowUpSave(v)).toBe(true);
    const outcome = await startReport(v, zone, modes, c);
    expect(outcome.kind).toBe('created');
    expect(c.save).toHaveBeenCalledWith(created.id, {
      incidentNum: '26-000042',
      cfsNum: 'C-1',
      localNum: '',
      description: 'Shoplifting',
      locationId: 'loc',
      occurredOn: '2026-11-26T14:30:00-06:00',
      occurredOnTimeZoneId: zone,
      chargeIdsToAdd: [charge.id],
      chargeIdsToRemove: [],
      // The create named the writer the reporting officer; the follow-up save leaves the officers as they are.
      officers: null,
      // The version the create answered, so the follow-up save is not refused (1.25 cleanup B).
      expectedVersion: created.version,
      // No span; the report time as the create stored it (none on this read-back).
      when: { occurredTo: null, reportedOn: null },
    });
  });

  it('never repeats the create when the follow-up save fails, and says what was not saved', async () => {
    const refusal = new ApiProblem(409, { code: 'record.lock.conflict' });
    const c = client(async () => {
      throw refusal;
    });
    const outcome = await startReport(values({ locationId: 'loc' }), zone, modes, c);
    expect(outcome).toEqual({ kind: 'partly-saved', incident: created, problem: refusal });
    expect(c.create).toHaveBeenCalledTimes(1);
  });

  it('reports a create whose read-back failed by its record number, and saves nothing more', async () => {
    const c = { create: vi.fn(async () => ({ recordNumber: 43 })), save: vi.fn() };
    const outcome = await startReport(values({ locationId: 'loc' }), zone, modes, c);
    expect(outcome).toEqual({ kind: 'no-id', recordNumber: 43 });
    expect(c.save).not.toHaveBeenCalled();
  });

  it('lets a refused create throw: nothing was created', async () => {
    const c = {
      create: vi.fn(async () => {
        throw new ApiProblem(400, { code: 'validation' });
      }),
      save: vi.fn(),
    };
    await expect(startReport(values(), zone, modes, c)).rejects.toBeInstanceOf(ApiProblem);
  });
});
