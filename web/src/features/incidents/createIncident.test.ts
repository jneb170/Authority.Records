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
    expect(toCreateRequest(values()).incidentNum).toBeNull();
    expect(toCreateRequest(values({ incidentNum: ' 26-9 ' })).incidentNum).toBe('26-9');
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
