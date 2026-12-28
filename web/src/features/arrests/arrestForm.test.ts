import { describe, expect, it } from 'vitest';
import type { Arrest, NameSnapshot } from './api';
import {
  arrestFormSchema,
  arrestValues,
  snapshotFields,
  snapshotLabels,
  snapshotServerFields,
  snapshotValues,
  toSnapshotRequest,
  toUpdateRequest,
  type ArrestFormValues,
  type FormContext,
  type SnapshotField,
} from './arrestForm';

const zone = 'America/Chicago';
const ctx: FormContext = {
  zone,
  modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' },
  arrestTypeRequired: false,
  timeUnknown: false,
};
const nameId = '11111111-1111-1111-1111-111111111111';

const arrest = (over: Partial<Arrest> = {}): Arrest => ({
  id: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
  recordNumber: 30001,
  agencyId: 'ag',
  jurisdictionId: 'j',
  nameId,
  nameRecordNumber: 10001,
  suspectName: 'Doe, John',
  arrestedAt: '2026-11-20T14:30:00',
  arrestedAtZone: 'CST',
  arrestedAtTimeUnknown: false,
  arrestNum: 'A-1',
  arrestTypeId: 'type-1',
  status: 'Draft',
  isFinalized: false,
  isLocked: true,
  lockedByUserId: 'me',
  createdBy: 'me',
  modifiedBy: null,
  createdAtUtc: '2026-11-20T20:31:00',
  updatedAtUtc: '2026-11-20T20:31:00',
  locationId: 'loc-1',
  primaryIncidentId: 'inc-1',
  atTimeOfName: {
    sourceNameId: nameId,
    sourceNameRecordNumber: 10001,
    nameType: 'Person',
    lastOrBusinessName: 'Doe',
    firstName: 'John',
    dateOfBirth: '1990-05-01T00:00:00',
    heightInches: 70,
    socialSecurityNumber: '***-**-1234',
    isCitizen: true,
    primaryAddress: { address: '1 Main St', locationId: 'loc-9', locationRecordNumber: 20009 },
  },
  ...over,
});

const snap = (v: ArrestFormValues) =>
  Object.fromEntries(snapshotFields.map((f) => [f, v[f]])) as Record<SnapshotField, string>;

const dirty =
  (...fields: (keyof ArrestFormValues)[]) =>
  (f: keyof ArrestFormValues) =>
    fields.includes(f);

const build = (values: ArrestFormValues, latest: Arrest, changed: (f: keyof ArrestFormValues) => boolean) => {
  const r = toUpdateRequest(values, latest, nameId, changed, ctx);
  if (r.kind !== 'ok') throw new Error(r.kind);
  return r.body;
};

describe('the arrest form', () => {
  const values = arrestValues(arrest(), zone);

  it('loads the record: the time as it came, the SSN only as the mask', () => {
    expect(values).toMatchObject({
      arrestedAt: '2026-11-20T14:30',
      arrestNum: 'A-1',
      sDateOfBirth: '1990-05-01',
      sHeight: '5\'10"',
      sSsn: '***-**-1234',
      sSsnMode: 'keep',
      sIsCitizen: 'yes',
      sPrimaryAddress: '1 Main St',
    });
  });

  it('sends a changed licence number in capitals, and an unchanged stored one as it was', () => {
    const snapshot = snapshotValues(null);
    const typed = { ...snapshot, sDriversLicenseNumber: 'ab12345' };
    expect(toSnapshotRequest(typed, undefined, (f) => f === 'sDriversLicenseNumber').driversLicenseNumber).toBe(
      'AB12345',
    );
    const stored = { driversLicenseNumber: 'ab12345' } as NameSnapshot;
    expect(toSnapshotRequest(typed, stored, () => false).driversLicenseNumber).toBe('ab12345');
  });

  it('starts a date-only arrest empty, and accepts it left empty', () => {
    const v = arrestValues(arrest({ arrestedAtTimeUnknown: true, arrestedAt: '2026-11-19T00:00:00' }), zone);
    expect(v.arrestedAt).toBe('');
    expect(arrestFormSchema({ ...ctx, timeUnknown: true }).safeParse(v).success).toBe(true);
    expect(arrestFormSchema(ctx).safeParse(v).success).toBe(false);
  });

  it('takes back an address shown with a name withheld, whose mark is longer than the name', () => {
    const shown = { ...values, sPrimaryAddress: `[Withheld]${'x'.repeat(500)}`, sSecondaryAddress: 'x'.repeat(500) };
    expect(arrestFormSchema(ctx).safeParse(shown).success).toBe(true);
    const over = { ...shown, sPrimaryAddress: `${shown.sPrimaryAddress}x`, sSecondaryAddress: 'x'.repeat(501) };
    expect(arrestFormSchema(ctx).safeParse(over).error?.issues.map((i) => i.path[0])).toEqual([
      'sPrimaryAddress',
      'sSecondaryAddress',
    ]);
    // In any other field the word is text like any other.
    expect(arrestFormSchema(ctx).safeParse({ ...values, sFbiNumber: '[Withheld]'.repeat(3) }).success).toBe(false);
  });

  it('mirrors the validator: lengths, ranges, dates, the SSN shape', () => {
    const r = arrestFormSchema(ctx).safeParse({
      ...values,
      arrestNum: 'x'.repeat(51),
      sLastOrBusinessName: ' ',
      sHeight: '10-1',
      sWeightLbs: '0',
      sDateOfBirth: 'not-a-date',
      sDeceasedDate: '2026-01-01',
      sSsnMode: 'replace',
      sSsn: '12-345',
      sFbiNumber: 'x'.repeat(21),
    });
    expect(r.success).toBe(false);
    const paths = r.error?.issues.map((i) => i.path[0]);
    expect(paths).toEqual(
      expect.arrayContaining([
        'arrestNum',
        'sLastOrBusinessName',
        'sHeight',
        'sWeightLbs',
        'sDateOfBirth',
        'sSsn',
        'sFbiNumber',
      ]),
    );
  });

  it('requires an arrest type only when the agency does', () => {
    const v = { ...values, arrestTypeId: '' };
    expect(arrestFormSchema(ctx).safeParse(v).success).toBe(true);
    expect(arrestFormSchema({ ...ctx, arrestTypeRequired: true }).safeParse(v).success).toBe(false);
  });

  it('refuses a time the clocks skipped, and asks which of a repeated hour, per the agency', () => {
    const skipped = { ...values, arrestedAt: '2026-03-08T02:30' };
    expect(arrestFormSchema(ctx).safeParse(skipped).success).toBe(false);
    expect(
      arrestFormSchema({
        ...ctx,
        modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'ShiftForward' },
      }).safeParse(skipped).success,
    ).toBe(true);
    const twice = { ...values, arrestedAt: '2026-11-01T01:30' };
    expect(arrestFormSchema(ctx).safeParse(twice).error?.issues[0]?.path).toEqual(['arrestedAtChoice']);
    expect(arrestFormSchema(ctx).safeParse({ ...twice, arrestedAtChoice: 'later' }).success).toBe(true);
  });

  it('does not check a time left as loaded against the agency zone', () => {
    const twice = { ...values, arrestedAt: '2026-11-01T01:30', arrestedAtChoice: undefined };
    const loaded = { arrestedAt: '2026-11-01T01:30', arrestedAtChoice: undefined };
    expect(arrestFormSchema({ ...ctx, loaded }).safeParse(twice).success).toBe(true);
    const skipped = { ...values, arrestedAt: '2026-03-08T02:30' };
    expect(
      arrestFormSchema({ ...ctx, loaded: { arrestedAt: '2026-03-08T02:30', arrestedAtChoice: undefined } }).safeParse(
        skipped,
      ).success,
    ).toBe(true);
    expect(arrestFormSchema({ ...ctx, loaded }).safeParse({ ...twice, arrestedAt: '2026-11-01T01:45' }).success).toBe(
      false,
    );
  });

  it('checks the snapshot only once it is edited, since an untouched one is not sent', () => {
    const blank = arrestValues(arrest({ atTimeOfName: null }), zone);
    expect(arrestFormSchema({ ...ctx, loadedSnapshot: snap(blank) }).safeParse(blank).success).toBe(true);
    const typed = { ...blank, sFirstName: 'John' };
    expect(arrestFormSchema({ ...ctx, loadedSnapshot: snap(blank) }).safeParse(typed).error?.issues[0]?.path).toEqual([
      'sLastOrBusinessName',
    ]);
    // A stored value the server would refuse (a height out of range) does not stop a save that leaves it alone.
    const stored = arrestValues(
      arrest({
        atTimeOfName: { ...(arrest().atTimeOfName as NonNullable<Arrest['atTimeOfName']>), heightInches: 500 },
      }),
      zone,
    );
    const schema = arrestFormSchema({ ...ctx, loadedSnapshot: snap(stored) });
    expect(schema.safeParse({ ...stored, arrestNum: 'A-5' }).success).toBe(true);
    expect(schema.safeParse({ ...stored, sFirstName: 'Jon' }).error?.issues[0]?.path).toEqual(['sHeight']);
  });
});

describe('the save body', () => {
  const values = arrestValues(arrest(), zone);

  it('sends untouched fields from the newest read, and leaves the snapshot out so the server keeps it', () => {
    const latest = arrest({ arrestNum: 'A-2 (changed by another user)', arrestTypeId: 'type-2' });
    const body = build({ ...values, arrestNum: 'ignored' }, latest, dirty());
    expect(body).toMatchObject({
      nameId,
      arrestNum: 'A-2 (changed by another user)',
      arrestTypeId: 'type-2',
      arrestedAt: '2026-11-20T14:30:00',
      arrestedAtChoice: null,
      entryTimeZoneId: zone,
      locationId: 'loc-1',
      primaryIncidentId: 'inc-1',
      atTimeOfName: null,
      charges: null,
      chargeIdsToAdd: [],
      incidentIdsToRemove: [],
    });
  });

  it('sends the answer to "from a motor vehicle stop" only when it was given here, no as well as yes', () => {
    const sent = (answer: string, changed = dirty('fromMotorVehicleStop')) =>
      build({ ...values, fromMotorVehicleStop: answer }, arrest(), changed).fromMotorVehicleStop;
    expect(sent('yes')).toBe(true);
    expect(sent('no')).toBe(false);
    expect(sent('yes', dirty())).toBeNull();
  });

  it('sends a changed field as typed, and a cleared one as null', () => {
    const body = build({ ...values, arrestNum: 'A-9', arrestTypeId: '' }, arrest(), dirty('arrestNum', 'arrestTypeId'));
    expect(body.arrestNum).toBe('A-9');
    expect(body.arrestTypeId).toBeNull();
  });

  it('sends a changed time on the clock with the zone, and the choice for a repeated hour', () => {
    const body = build(
      { ...values, arrestedAt: '2026-11-01T01:30', arrestedAtChoice: 'later' },
      arrest(),
      dirty('arrestedAt'),
    );
    expect(body.arrestedAt).toBe('2026-11-01T01:30:00');
    expect(body.arrestedAtChoice).toBe(0);
    const assumed = toUpdateRequest(
      { ...values, arrestedAt: '2026-11-01T01:30', arrestedAtChoice: undefined },
      arrest(),
      nameId,
      dirty('arrestedAt'),
      { zone, modes: { ambiguousLocalTime: 'AssumeStandard', nonexistentLocalTime: 'Reject' } },
    );
    // Not asked: none is sent, so the server applies the agency's current setting.
    expect(assumed.kind === 'ok' && assumed.body.arrestedAtChoice).toBeNull();
    const daylight = build(
      { ...values, arrestedAt: '2026-11-01T01:30', arrestedAtChoice: 'earlier' },
      arrest(),
      dirty('arrestedAt'),
    );
    expect(daylight.arrestedAtChoice).toBe(1);
  });

  it('never re-sends a stale time because only its repeated-hour choice was answered', () => {
    const loaded = arrestValues(arrest({ arrestedAt: '2026-11-01T01:30:00', arrestedAtZone: 'CDT' }), zone);
    // Another user moved the arrest to 15:00 meanwhile; this user only re-answered the choice for 01:30.
    const latest = arrest({ arrestedAt: '2026-11-01T15:00:00', arrestedAtZone: 'CST' });
    const body = build({ ...loaded, arrestedAtChoice: 'later' }, latest, dirty('arrestedAtChoice'));
    expect(body.arrestedAt).toBe('2026-11-01T15:00:00');
    expect(body.arrestedAtChoice).toBeNull();
    // Still the newest read's time: the re-answered choice goes.
    const same = build(
      { ...loaded, arrestedAtChoice: 'later' },
      arrest({ arrestedAt: '2026-11-01T01:30:00' }),
      dirty('arrestedAtChoice'),
    );
    expect(same.arrestedAtChoice).toBe(0);
  });

  it('keeps a date-only arrest as read while its time field is left empty', () => {
    const latest = arrest({ arrestedAtTimeUnknown: true, arrestedAt: '2026-11-19T00:00:00' });
    const v = arrestValues(latest, zone);
    expect(build({ ...v, arrestNum: 'A-3' }, latest, dirty('arrestNum')).arrestedAt).toBe('2026-11-19T00:00:00');
  });

  it('sends the whole snapshot once one field is edited, the SSN as the mask', () => {
    const latest = arrest();
    const body = build({ ...values, sFirstName: 'Jon' }, latest, dirty('sFirstName'));
    expect(body.atTimeOfName).toMatchObject({
      nameType: 'Person',
      lastOrBusinessName: 'Doe',
      firstName: 'Jon',
      dateOfBirth: '1990-05-01',
      heightInches: 70,
      socialSecurityNumber: '***-**-1234',
      isCitizen: true,
      primaryAddress: { address: '1 Main St', locationId: 'loc-9', locationRecordNumber: 20009 },
    });
  });

  it('loads the ethnicity beside the race, and sends it as kept, changed or cleared', () => {
    // citation-race-or-ethnicity.md, decision 1: the snapshot carries an ethnicity (shared with the citation's defendant).
    const latest = arrest({
      atTimeOfName: { ...(arrest().atTimeOfName as NameSnapshot), raceId: 'race-w', ethnicityId: 'eth-h' },
    });
    const loaded = arrestValues(latest, zone);
    expect([loaded.sRaceId, loaded.sEthnicityId]).toEqual(['race-w', 'eth-h']);

    // Another field edited: the ethnicity goes as stored.
    expect(build({ ...loaded, sFirstName: 'Jon' }, latest, dirty('sFirstName')).atTimeOfName).toMatchObject({
      raceId: 'race-w',
      ethnicityId: 'eth-h',
    });
    expect(build({ ...loaded, sEthnicityId: 'eth-n' }, latest, dirty('sEthnicityId')).atTimeOfName?.ethnicityId).toBe(
      'eth-n',
    );
    expect(build({ ...loaded, sEthnicityId: '' }, latest, dirty('sEthnicityId')).atTimeOfName?.ethnicityId).toBeNull();
    expect(snapshotLabels.sEthnicityId).toBe('Ethnicity');
    expect(snapshotServerFields.ethnicityid).toBe('sEthnicityId');
  });

  it('sends a height as typed in inches, and none when the box is cleared', () => {
    const latest = arrest();
    for (const [typed, inches] of [
      ['5-11', 71],
      ['511', 71],
      ['71', 71],
      ['', null],
    ] as const)
      expect(build({ ...values, sHeight: typed }, latest, dirty('sHeight')).atTimeOfName?.heightInches).toBe(inches);
  });

  it('replaces or clears the SSN only when the user says so', () => {
    const replaced = build(
      { ...values, sSsnMode: 'replace', sSsn: '123-45-6780' },
      arrest(),
      dirty('sSsnMode', 'sSsn'),
    );
    expect(replaced.atTimeOfName?.socialSecurityNumber).toBe('123-45-6780');
    const cleared = build({ ...values, sSsnMode: 'replace', sSsn: '' }, arrest(), dirty('sSsnMode', 'sSsn'));
    expect(cleared.atTimeOfName?.socialSecurityNumber).toBeNull();
    const kept = build({ ...values, sSsnMode: 'keep', sFbiNumber: 'F1' }, arrest(), dirty('sFbiNumber'));
    expect(kept.atTimeOfName?.socialSecurityNumber).toBe('***-**-1234');
  });

  it('keeps the address link when only its text changes', () => {
    const body = build({ ...values, sPrimaryAddress: '2 Main St' }, arrest(), dirty('sPrimaryAddress'));
    expect(body.atTimeOfName?.primaryAddress).toEqual({
      address: '2 Main St',
      locationId: 'loc-9',
      locationRecordNumber: 20009,
    });
  });

  it('never puts snapshot edits on another arrestee', () => {
    const latest = arrest({ nameId: '22222222-2222-2222-2222-222222222222' });
    expect(toUpdateRequest({ ...values, sFirstName: 'Jon' }, latest, nameId, dirty('sFirstName'), ctx).kind).toBe(
      'arrestee-changed',
    );
    // Without snapshot edits the new arrestee is kept, and the snapshot left to the server.
    const r = toUpdateRequest({ ...values, arrestNum: 'A-4' }, latest, nameId, dirty('arrestNum'), ctx);
    expect(r.kind === 'ok' && r.body.nameId).toBe('22222222-2222-2222-2222-222222222222');
  });

  it('sends nothing for an arrest without a linked name', () => {
    expect(toUpdateRequest(values, arrest({ nameId: null }), null, dirty(), ctx).kind).toBe('no-name');
  });

  it('sends the staged links, and no snapshot with a new arrestee even if it was edited', () => {
    const links = {
      nameId: '33333333-3333-3333-3333-333333333333',
      primaryIncidentId: 'inc-2',
      incidentIdsToAdd: ['inc-2'],
      incidentIdsToRemove: ['inc-1'],
      charges: null,
      primaryConflicts: [],
      refreshSnapshot: false,
    };
    const r = toUpdateRequest({ ...values, sFirstName: 'Jon' }, arrest(), nameId, dirty('sFirstName'), ctx, links);
    expect(r.kind === 'ok' && r.body).toMatchObject({
      nameId: links.nameId,
      primaryIncidentId: 'inc-2',
      incidentIdsToAdd: ['inc-2'],
      incidentIdsToRemove: ['inc-1'],
      atTimeOfName: null,
    });
  });

  it('copies the details afresh from the name record when staged, sending no snapshot, edited or not', () => {
    const links = {
      nameId,
      refreshSnapshot: true,
      primaryIncidentId: null,
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
      charges: null,
      primaryConflicts: [],
    };
    const r = toUpdateRequest({ ...values, sFirstName: 'Jon' }, arrest(), nameId, dirty('sFirstName'), ctx, links);
    expect(r.kind === 'ok' && r.body).toMatchObject({ nameId, refreshAtTimeOfName: true, atTimeOfName: null });
    // Not staged: nothing is copied, and the edited snapshot goes.
    const plain = toUpdateRequest({ ...values, sFirstName: 'Jon' }, arrest(), nameId, dirty('sFirstName'), ctx, {
      ...links,
      refreshSnapshot: false,
    });
    expect(plain.kind === 'ok' && plain.body.refreshAtTimeOfName).toBe(false);
    expect(plain.kind === 'ok' && plain.body.atTimeOfName?.firstName).toBe('Jon');
  });

  it('never asks the server to copy again over another arrestee, whose details it copies anyway', () => {
    const links = {
      nameId: '33333333-3333-3333-3333-333333333333',
      refreshSnapshot: true,
      primaryIncidentId: null,
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
      charges: null,
      primaryConflicts: [],
    };
    const r = toUpdateRequest(values, arrest(), nameId, dirty(), ctx, links);
    expect(r.kind === 'ok' && r.body).toMatchObject({ refreshAtTimeOfName: false, atTimeOfName: null });
  });

  it('sends the charges as the whole list, never as ids beside it', () => {
    const charges = [
      { chargeId: 'c2', lineId: null, counts: 2, offenseDate: '2026-11-01', familyViolence: true },
      { chargeId: 'c1', lineId: 'l1', counts: 1, offenseDate: null, familyViolence: null },
    ];
    const links = {
      nameId,
      primaryIncidentId: null,
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
      charges,
      primaryConflicts: [],
      refreshSnapshot: false,
    };
    const r = toUpdateRequest(values, arrest(), nameId, dirty(), ctx, links);
    expect(r.kind === 'ok' && r.body).toMatchObject({ charges, chargeIdsToAdd: [], chargeIdsToRemove: [] });
  });

  it('can give an arrest with no name its arrestee', () => {
    const links = {
      nameId: nameId,
      primaryIncidentId: null,
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
      charges: null,
      primaryConflicts: [],
      refreshSnapshot: false,
    };
    const r = toUpdateRequest(values, arrest({ nameId: null }), null, dirty(), ctx, links);
    expect(r.kind === 'ok' && r.body.nameId).toBe(nameId);
  });
});
