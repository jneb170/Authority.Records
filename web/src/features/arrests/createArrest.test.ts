import { describe, expect, it, vi } from 'vitest';
import type { Arrest } from './api';
import {
  createArrest,
  droppedIncidents,
  needsFollowUpSave,
  newArrestDefaults,
  nextArrestDefaults,
  newArrestSchema,
  toCreateRequest,
  isJuvenileArrest,
  toCustodyRequest,
  toFollowUpRequest,
  type CreateApi,
  type NewArrestPicks,
  type NewArrestValues,
} from './createArrest';
import { addCharge, changeLine, type ChargeLine } from './chargeLines';

const zone = 'America/Chicago';
const modes = { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } as const;
const values = (over: Partial<NewArrestValues> = {}): NewArrestValues => ({
  ...newArrestDefaults(zone, Date.UTC(2026, 10, 20, 20, 30)),
  nameId: 'n1',
  ...over,
});
const incA = { id: 'ia', recordNumber: 10011, incidentNum: '26-000111' };
const incB = { id: 'ib', recordNumber: 10022, incidentNum: '26-000222' };
const added = addCharge([], { id: 'c2', offenseName: 'Theft', isActive: true, isCitationEligible: false }, '');
const [theft] = changeLine(added.lines, added.key, { counts: '3', familyViolence: 'no' }) as [ChargeLine];
const picks = (over: Partial<NewArrestPicks> = {}): NewArrestPicks => ({
  primary: undefined,
  others: [],
  charges: [],
  ...over,
});
const created = {
  id: 'a1',
  recordNumber: 30001,
  nameId: 'n1',
  arrestedAt: '2026-11-20T14:30:00',
  arrestNum: 'AR-2026-000001',
  locationId: null,
  primaryIncidentId: 'ia',
  version: 'v1',
} as unknown as Arrest;

describe('a new arrest', () => {
  it('starts at now on the agency clock, with no arrestee', () => {
    expect(newArrestDefaults(zone, Date.UTC(2026, 10, 20, 20, 30))).toMatchObject({
      arrestedAt: '2026-11-20T14:30',
      nameId: '',
      timeUnknown: false,
    });
  });

  it('asks for the arrestee, and for the time, or the date when the time is unknown', () => {
    const schema = newArrestSchema({ zone, modes });
    const errors = (v: NewArrestValues) =>
      schema.safeParse(v).error?.issues.map((i) => `${String(i.path[0])}: ${i.message}`) ?? [];
    expect(errors(values({ nameId: '', arrestTypeId: 't1' }))).toEqual(['nameId: Choose the arrestee.']);
    // Never the arrest type, even where the agency requires one: a new arrest is not final, and the screen warns.
    expect(errors(values({ arrestTypeId: '' }))).toEqual([]);
    expect(errors(values({ arrestTypeId: 't1', timeUnknown: true, arrestedAt: '2026-11-20' }))).toEqual([]);
    expect(errors(values({ arrestTypeId: 't1', timeUnknown: true, arrestedAt: '' }))).toEqual([
      'arrestedAt: Enter the date of the arrest.',
    ]);
    // The hour the clocks went back, in an agency that asks: the user says which.
    expect(errors(values({ arrestTypeId: 't1', arrestedAt: '2026-11-01T01:30' }))).toEqual([
      'arrestedAtChoice: Choose which of the two times you mean.',
    ]);
    expect(errors(values({ arrestTypeId: 't1', arrestedAt: '2026-03-08T02:30' }))[0]).toMatch(/does not exist/);
  });

  it('creates with the incidents by record number, the primary first, and a date alone when the time is unknown', () => {
    expect(toCreateRequest(values(), picks({ primary: incA, others: [incB] }), zone, modes)).toEqual({
      nameId: 'n1',
      arrestedAt: '2026-11-20T14:30:00',
      arrestedAtTimeUnknown: false,
      arrestedAtChoice: null,
      entryTimeZoneId: zone,
      arrestNum: null,
      incidentRecordNumbers: [10011, 10022],
      primaryIncidentId: 'ia',
      locationId: null,
      fromMotorVehicleStop: null,
    });
    expect(
      toCreateRequest(values({ timeUnknown: true, arrestedAt: '2026-11-20' }), picks(), zone, modes),
    ).toMatchObject({ arrestedAt: '2026-11-20', arrestedAtTimeUnknown: true });
    expect(
      toCreateRequest(values({ arrestedAt: '2026-11-01T01:30', arrestedAtChoice: 'later' }), picks(), zone, modes)
        .arrestedAtChoice,
    ).toBe(0);
  });

  it('saves the type and charges in a second step, from the arrest as created', () => {
    expect(needsFollowUpSave(values(), picks())).toBe(false);
    expect(needsFollowUpSave(values({ arrestTypeId: 't1' }), picks())).toBe(true);
    expect(toFollowUpRequest(values({ arrestTypeId: 't1' }), picks({ charges: [theft] }), created, zone)).toEqual({
      nameId: 'n1',
      arrestedAt: '2026-11-20T14:30:00',
      arrestedAtChoice: null,
      entryTimeZoneId: zone,
      arrestNum: 'AR-2026-000001',
      arrestTypeId: 't1',
      locationId: null,
      primaryIncidentId: 'ia',
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
      atTimeOfName: null,
      expectedVersion: 'v1',
      arrestedAtTimeUnknown: null,
      refreshAtTimeOfName: false,
      officers: null,
      // Null keeps the answer (1.17, A5).
      fromMotorVehicleStop: null,
      charges: [{ chargeId: 'c2', lineId: null, counts: 3, offenseDate: null, familyViolence: false }],
    });
  });

  it('never creates twice: a failed second step is an outcome, and a role that cannot read gets the number', async () => {
    const save = vi.fn().mockRejectedValue(new Error('refused'));
    const create = vi.fn().mockResolvedValue(created);
    const saveCustody = vi.fn();
    const outcome = await createArrest(values({ arrestTypeId: 't1' }), picks(), zone, modes, {
      create,
      save,
      saveCustody,
    });
    expect(outcome.kind).toBe('partly-saved');
    expect(create).toHaveBeenCalledTimes(1);
    const noRead = await createArrest(values({ arrestTypeId: 't1' }), picks(), zone, modes, {
      create: vi.fn().mockResolvedValue({ recordNumber: 30002 }),
      save,
      saveCustody,
    });
    expect(noRead).toEqual({ kind: 'no-id', recordNumber: 30002 });
    expect(save).toHaveBeenCalledTimes(1);
    expect(saveCustody).not.toHaveBeenCalled();
  });

  it('saves where the person went by itself, with what that answer asks, whatever became of the second step', async () => {
    expect(toCustodyRequest(values(), zone)).toBeUndefined();
    const typed = { custodyFacilityId: 'jail-1', custodyPlace: ' Medical City Plano ' };
    const sent = (custodyAnswer: string) => toCustodyRequest(values({ ...typed, custodyAnswer }), zone);
    expect(sent('Jail')).toMatchObject({ expectedVersion: null, facilityId: 'jail-1', placeName: null });
    expect(sent('Hospital')).toMatchObject({ facilityId: null, placeName: 'Medical City Plano' });
    expect(sent('CitedAndReleased')).toMatchObject({ facilityId: null, placeName: null, juvenile: null });
    // A juvenile's: the one field holds the item of the answer's own list.
    expect(sent('ProcessingOffice')).toMatchObject({
      facilityId: null,
      juvenile: { processingOfficeId: 'jail-1', facilityId: null },
    });
    expect(sent('JuvenileFacility')).toMatchObject({
      facilityId: null,
      juvenile: { processingOfficeId: null, facilityId: 'jail-1' },
    });
    expect(sent('School')).toMatchObject({ placeName: 'Medical City Plano', juvenile: null });

    const refused = new Error('refused');
    const run = (api: Partial<CreateApi>) =>
      createArrest(values({ arrestTypeId: 't1', custodyAnswer: 'Jail' }), picks(), zone, modes, {
        create: () => Promise.resolve(created),
        save: () => Promise.resolve(created),
        saveCustody: () => Promise.resolve(),
        ...api,
      });
    expect(await run({})).toEqual({ kind: 'created', arrest: created });
    const saveCustody = vi.fn();
    expect(await run({ save: () => Promise.reject(refused), saveCustody })).toMatchObject({ kind: 'partly-saved' });
    expect(saveCustody).toHaveBeenCalledWith(created.id, expect.objectContaining({ answer: 'Jail' }));
    expect(await run({ saveCustody: () => Promise.reject(refused) })).toMatchObject({
      kind: 'created',
      custodyProblem: refused,
    });
  });

  it('names the incidents the create did not link', () => {
    expect(droppedIncidents([incA, incB], ['ia'])).toEqual([incB]);
  });
});

describe('whether a juvenile’s answers are offered', () => {
  it.each([
    ['the day before turning 17', '2009-11-21', [], true],
    ['on the 17th birthday', '2009-11-20', [], false],
    ['16 at the offense and 17 at the arrest', '2009-11-20', ['', '2026-10-01'], true],
    ['16 at the offense and 18 at the arrest', '2008-11-20', ['2024-12-01'], false],
    ['the day before turning 18, for an offense at 16', '2008-11-21', ['2024-12-01'], true],
    ['no date of birth', null, ['2024-12-01'], false],
  ])('%s', (_, born, offenses, expected) => {
    expect(isJuvenileArrest(born, '2026-11-20', offenses, 17)).toBe(expected);
  });

  it('goes by the state’s own age, and waits for the date of the arrest', () => {
    expect(isJuvenileArrest('2009-11-20', '2026-11-20', [], 18)).toBe(true);
    expect(isJuvenileArrest('2015-01-01', undefined, [], 17)).toBe(false);
  });

  it('has the birthday of one born on February 29 on the 28th in other years, as the server does', () => {
    expect(isJuvenileArrest('2008-02-29', '2025-02-27', [], 17)).toBe(true);
    expect(isJuvenileArrest('2008-02-29', '2025-02-28', [], 17)).toBe(false);
    expect(isJuvenileArrest('2007-02-28', '2024-02-28', [], 17)).toBe(false);
    expect(isJuvenileArrest('2004-02-29', '2024-02-28', [], 20)).toBe(true);
  });
});

describe('the form for the next arrest', () => {
  it('keeps the time, the place and the type, and clears the arrestee and the arrest number', () => {
    const previous = {
      ...newArrestDefaults(zone, Date.UTC(2026, 10, 20, 20, 30)),
      nameId: 'n-1',
      arrestNum: 'A-9',
      arrestTypeId: 'type-1',
      locationId: 'loc-1',
      arrestedAt: '2026-11-20T14:05',
      arrestedAtChoice: 'later' as const,
      fromMotorVehicleStop: 'yes',
      custodyAnswer: 'Jail',
      custodyFacilityId: 'jail-1',
      custodyPlace: '',
    };
    expect(nextArrestDefaults(zone, previous, Date.UTC(2026, 10, 21, 1, 0))).toEqual({
      nameId: '',
      arrestNum: '',
      arrestTypeId: 'type-1',
      locationId: 'loc-1',
      timeUnknown: false,
      arrestedAt: '2026-11-20T14:05',
      arrestedAtChoice: 'later',
      // The next arrest is usually from the same stop.
      fromMotorVehicleStop: 'yes',
      // Where that person went says nothing of the next.
      custodyAnswer: '',
      custodyFacilityId: '',
      custodyPlace: '',
    });
  });
});
