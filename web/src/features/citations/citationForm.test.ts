// The citation's form and bodies: a save that changes one field sends everything else back exactly as the newest read
// has it (a part left out is deleted by the server), and the time rules the form can check before the server does.
import { describe, expect, it } from 'vitest';
import type { Citation } from './api';
import {
  citationFormSchema,
  citationServerFields,
  citationValues,
  defendantMoved,
  loadedSnapshotOf,
  manualFlags,
  officerNameRequiredMessage,
  newCitationDefaults,
  newCitationSchema,
  toCreateCitationRequest,
  toUpdateCitationRequest,
  type CitationFormValues,
} from './citationForm';

const zone = 'America/Chicago';
const modes = { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' };
// 2026-11-29 12:00 in Chicago.
const now = Date.UTC(2026, 10, 29, 18, 0);

const stored: Citation = {
  id: 'c1',
  recordNumber: 40001,
  jurisdictionId: 'j',
  agencyId: 'a',
  version: 'v7',
  citationNum: 'CT-1',
  description: 'Speeding',
  issueDate: '2026-11-20T14:05:00',
  issuedAtZone: 'CST',
  issuedAtTimeUnknown: false,
  isIssued: true,
  isLocked: true,
  lockedByUserId: 'me',
  courtId: 'court1',
  locationId: 'loc1',
  defendantNameId: 'name1',
  defendantName: 'Reyes, Ana',
  defendantNameRecordNumber: 20001,
  createdBy: 'me',
  modifiedBy: null,
  createdAtUtc: '2026-11-20T20:05:00',
  updatedAtUtc: '2026-11-20T20:05:00',
  courtAppearanceZone: 'America/Chicago',
  atTimeOfName: {
    sourceNameId: 'name1',
    sourceNameRecordNumber: 20001,
    nameType: 'Person',
    lastOrBusinessName: 'Reyes',
    socialSecurityNumber: '***-**-1234',
    isCitizen: true,
  },
  officerProfile: {
    sourceNameId: null,
    sourceNameRecordNumber: null,
    officerName: 'Ofc. Chen',
    title: 'Officer',
    badgeOrIdentifier: '412',
    unitNumber: '12',
  },
  vehicle: {
    plateNumber: 'ABC1234',
    plateStateId: 'tx',
    plateYear: 2026,
    modelYear: 2019,
    make: 'Ford',
    style: 'PK',
    color: 'Blue',
    isCommercial: false,
    carriesHazardousMaterial: false,
  },
  offenseDetails: {
    violationSourceTypeId: 'src',
    violationSection: '545.351',
    violationGroupId: 'grp',
    primaryViolationDescription: 'Speeding 15 over',
    speedMph: 50,
    zoneMph: 35,
    speedBandId: 'band',
    narrativeOtherViolations: null,
    occurredAtText: '15th St & K Ave',
    courtAppearanceDateTime: '2026-12-15T09:00:00',
    courtAppearanceLocationId: 'court-loc',
    defendantDemandedEarlierHearing: false,
    affidavitSignedDate: '2026-11-20T00:00:00',
    complainantSignatureText: 'Chen',
    defendantSignatureText: 'Reyes',
    receiptNumber: 'R-9',
    acceptedBondNotes: null,
  },
  texasDetails: { docketNumber: 'D-1', pageNumber: '3' },
  violationFlags: [{ key: 'UnableToStop' }],
  needsCorrection: false,
} as unknown as Citation;

const none = () => false;
const only =
  (...fields: (keyof CitationFormValues)[]) =>
  (f: keyof CitationFormValues) =>
    fields.includes(f);

describe('the citation save body', () => {
  it('sends the answer to "from a motor vehicle stop" only when it was given here, no as well as yes', () => {
    const sent = (answer: string, ...changed: (keyof CitationFormValues)[]) =>
      toUpdateCitationRequest(
        { ...citationValues(stored, zone), fromMotorVehicleStop: answer },
        stored,
        only(...changed),
        { zone, modes },
        'v7',
      ).fromMotorVehicleStop;
    expect(sent('yes', 'fromMotorVehicleStop')).toBe(true);
    expect(sent('no', 'fromMotorVehicleStop')).toBe(false);
    expect(sent('yes')).toBeNull();
  });

  it('sends every part back exactly as read, so a change to one field deletes nothing', () => {
    const values = { ...citationValues(stored, zone), description: 'Speeding in a school zone' };
    const body = toUpdateCitationRequest(values, stored, only('description'), { zone, modes }, 'v7');
    expect(body).toEqual({
      issueDate: '2026-11-20T14:05:00',
      issueDateChoice: null,
      issueTimeUnknown: null,
      entryTimeZoneId: zone,
      expectedVersion: 'v7',
      citationNum: 'CT-1',
      description: 'Speeding in a school zone',
      courtId: 'court1',
      locationId: 'loc1',
      defendantNameId: 'name1',
      // Null with the same defendant keeps the snapshot; the SSN mask is never sent.
      atTimeOfName: null,
      refreshAtTimeOfName: false,
      // Null keeps the answer (1.17, A5).
      fromMotorVehicleStop: null,
      // Null keeps the flags.
      violationFlags: null,
      officerProfile: {
        sourceNameId: null,
        sourceNameRecordNumber: null,
        officerName: 'Ofc. Chen',
        title: 'Officer',
        badgeOrIdentifier: '412',
        unitNumber: '12',
      },
      vehicle: {
        plateNumber: 'ABC1234',
        plateStateId: 'tx',
        plateYear: 2026,
        modelYear: 2019,
        make: 'Ford',
        style: 'PK',
        color: 'Blue',
        isCommercial: false,
        carriesHazardousMaterial: false,
      },
      offenseDetails: {
        violationSourceTypeId: 'src',
        violationSection: '545.351',
        violationGroupId: 'grp',
        primaryViolationDescription: 'Speeding 15 over',
        speedMph: 50,
        zoneMph: 35,
        speedBandId: 'band',
        narrativeOtherViolations: null,
        occurredAtText: '15th St & K Ave',
        courtAppearanceDateTime: '2026-12-15T09:00:00',
        courtAppearanceLocationId: 'court-loc',
        defendantDemandedEarlierHearing: false,
        // The read's date-time goes back as the date the save takes.
        affidavitSignedDate: '2026-11-20',
        complainantSignatureText: 'Chen',
        defendantSignatureText: 'Reyes',
        receiptNumber: 'R-9',
        acceptedBondNotes: null,
      },
      texasDetails: { docketNumber: 'D-1', pageNumber: '3' },
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
      // None typed.
      correctionReason: null,
    });
    expect(JSON.stringify(body)).not.toContain('***');
  });

  it('sends the correction reason trimmed for an issued citation, and none for one not yet issued', () => {
    const values = { ...citationValues(stored, zone), correctionReason: '  Wrong court on the copy  ' };
    expect(
      toUpdateCitationRequest(values, stored, only('correctionReason'), { zone, modes }, null).correctionReason,
    ).toBe('Wrong court on the copy');
    const pending = { ...stored, isIssued: false } as Citation;
    expect(
      toUpdateCitationRequest(values, pending, only('correctionReason'), { zone, modes }, null).correctionReason,
    ).toBeNull();
    expect(
      toUpdateCitationRequest({ ...values, correctionReason: '   ' }, stored, none, { zone, modes }, null)
        .correctionReason,
    ).toBeNull();
  });

  it('keeps what another user saved meanwhile in every field this user did not change', () => {
    const loaded = citationValues(stored, zone);
    const latest = { ...stored, description: 'Changed by someone else', courtId: 'court2' } as Citation;
    const body = toUpdateCitationRequest(
      { ...loaded, citationNum: 'CT-2' },
      latest,
      only('citationNum'),
      { zone, modes },
      'v7',
    );
    expect(body.citationNum).toBe('CT-2');
    expect(body.description).toBe('Changed by someone else');
    expect(body.courtId).toBe('court2');
  });

  it('sends a part the record does not have as null, as read', () => {
    const bare = {
      ...stored,
      officerProfile: null,
      vehicle: null,
      offenseDetails: null,
      texasDetails: null,
    } as Citation;
    const body = toUpdateCitationRequest(citationValues(bare, zone), bare, none, { zone, modes }, null);
    expect([body.officerProfile, body.vehicle, body.offenseDetails, body.texasDetails]).toEqual([
      null,
      null,
      null,
      null,
    ]);
  });

  it('sends a changed time in the agency zone as known, and an untouched date-only time as it was', () => {
    const values = { ...citationValues(stored, zone), issueDate: '2026-11-21T08:30' };
    const changedBody = toUpdateCitationRequest(values, stored, only('issueDate'), { zone, modes }, 'v7');
    expect(changedBody).toMatchObject({
      issueDate: '2026-11-21T08:30:00',
      issueTimeUnknown: false,
      entryTimeZoneId: zone,
    });

    const dateOnly = { ...stored, issueDate: '2026-11-20T00:00:00', issuedAtTimeUnknown: true } as Citation;
    const kept = toUpdateCitationRequest(citationValues(dateOnly, zone), dateOnly, none, { zone, modes }, 'v7');
    expect(kept).toMatchObject({ issueDate: '2026-11-20T00:00:00', issueTimeUnknown: null, issueDateChoice: null });
  });

  it('sends the choice for a repeated hour only when the agency asks', () => {
    // 2026-11-01 01:30 happened twice in Chicago.
    const values = {
      ...citationValues(stored, zone),
      issueDate: '2026-11-01T01:30',
      issueDateChoice: 'later' as const,
    };
    const asked = toUpdateCitationRequest(values, stored, only('issueDate', 'issueDateChoice'), { zone, modes }, null);
    expect(asked.issueDateChoice).toBe(0);
    const setting = toUpdateCitationRequest(
      values,
      stored,
      only('issueDate', 'issueDateChoice'),
      { zone, modes: { ...modes, ambiguousLocalTime: 'Earlier' } },
      null,
    );
    expect(setting.issueDateChoice).toBeNull();
  });

  it('clears a changed text field to null when it is blanked', () => {
    const values = { ...citationValues(stored, zone), description: '   ', courtId: '' };
    const body = toUpdateCitationRequest(values, stored, only('description', 'courtId'), { zone, modes }, null);
    expect(body.description).toBeNull();
    expect(body.courtId).toBeNull();
  });
});

describe('the incident and charge links in the save body', () => {
  it('sends empty lists when nothing is staged', () => {
    const body = toUpdateCitationRequest(citationValues(stored, zone), stored, none, { zone, modes }, 'v7');
    expect(body).toMatchObject({
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
    });
  });

  it('carries the reconciled lists as given', () => {
    const links = {
      incidentIdsToAdd: ['i2'],
      incidentIdsToRemove: ['i1'],
      chargeIdsToAdd: ['c2'],
      chargeIdsToRemove: ['c1'],
    };
    const body = toUpdateCitationRequest(
      citationValues(stored, zone),
      stored,
      none,
      { zone, modes },
      'v7',
      undefined,
      links,
    );
    expect(body).toMatchObject(links);
    // Nothing else changes with them: the citation goes back as read.
    expect(body).toMatchObject({
      description: stored.description,
      citationNum: stored.citationNum,
      atTimeOfName: null,
    });
  });
});

describe('the defendant and the snapshot in the save body', () => {
  const values = citationValues(stored, zone);

  it('leaves an untouched snapshot out, so the server keeps it, and the defendant as read', () => {
    const body = toUpdateCitationRequest(values, stored, none, { zone, modes }, 'v7');
    expect(body).toMatchObject({ defendantNameId: 'name1', atTimeOfName: null, refreshAtTimeOfName: false });
  });

  it('sends an edited snapshot whole, the untouched fields as the newest read has them and the SSN as its mask', () => {
    const latest = {
      ...stored,
      atTimeOfName: { ...stored.atTimeOfName, firstName: 'Ana', middleName: 'Lucia', heightInches: 64 },
    } as Citation;
    const body = toUpdateCitationRequest(
      { ...values, sLastOrBusinessName: 'Reyes-Ortiz', sFirstName: 'Anna' },
      latest,
      only('sLastOrBusinessName', 'sFirstName'),
      { zone, modes },
      'v7',
    );
    expect(body.defendantNameId).toBe('name1');
    expect(body.atTimeOfName).toMatchObject({
      nameType: 'Person',
      lastOrBusinessName: 'Reyes-Ortiz',
      firstName: 'Anna',
      // Another user's since this form loaded: kept, not reverted.
      middleName: 'Lucia',
      heightInches: 64,
      // The mask goes back with the same defendant: the API keeps the stored number.
      socialSecurityNumber: '***-**-1234',
      isCitizen: true,
    });
  });

  it('sends a replaced SSN as typed, and a blanked one as null', () => {
    const replaced = toUpdateCitationRequest(
      { ...values, sSsnMode: 'replace', sSsn: ' 123-45-6789 ' },
      stored,
      only('sSsnMode', 'sSsn'),
      { zone, modes },
      'v7',
    );
    expect(replaced.atTimeOfName?.socialSecurityNumber).toBe('123-45-6789');
    const blanked = toUpdateCitationRequest(
      { ...values, sSsnMode: 'replace', sSsn: '' },
      stored,
      only('sSsnMode', 'sSsn'),
      { zone, modes },
      'v7',
    );
    expect(blanked.atTimeOfName).not.toBeNull();
    expect(blanked.atTimeOfName?.socialSecurityNumber).toBeNull();
  });

  it('never sends a snapshot, nor so an SSN mask, with another defendant: the server copies theirs', () => {
    const body = toUpdateCitationRequest(
      { ...values, sFirstName: 'Typed for Ana' },
      stored,
      only('sFirstName'),
      { zone, modes },
      'v7',
      { stagedId: 'name2' },
    );
    expect(body).toMatchObject({ defendantNameId: 'name2', atTimeOfName: null, refreshAtTimeOfName: false });
  });

  it('asks the server to copy the details afresh, with no snapshot, and only for a defendant there is', () => {
    const body = toUpdateCitationRequest(values, stored, only('sFirstName'), { zone, modes }, 'v7', { refresh: true });
    expect(body).toMatchObject({ defendantNameId: 'name1', atTimeOfName: null, refreshAtTimeOfName: true });
    const none2 = { ...stored, defendantNameId: null } as Citation;
    expect(toUpdateCitationRequest(values, none2, none, { zone, modes }, 'v7', { refresh: true })).toMatchObject({
      defendantNameId: null,
      refreshAtTimeOfName: false,
    });
  });

  it('a staged defendant who is already the defendant changes nothing and keeps an edited snapshot', () => {
    const body = toUpdateCitationRequest(
      { ...values, sFirstName: 'Anna' },
      stored,
      only('sFirstName'),
      { zone, modes },
      'v7',
      { stagedId: 'name1' },
    );
    expect(body.defendantNameId).toBe('name1');
    expect(body.atTimeOfName).toMatchObject({ firstName: 'Anna', socialSecurityNumber: '***-**-1234' });
  });

  it('stops a snapshot edited for one defendant from landing on another', () => {
    const moved = { ...stored, defendantNameId: 'name9' } as Citation;
    expect(defendantMoved(moved, 'name1', only('sFirstName'), undefined)).toBe(true);
    expect(defendantMoved(moved, 'name1', none, { refresh: true })).toBe(true);
    // Nothing typed in the snapshot, or another defendant chosen here: nothing lands on the wrong person.
    expect(defendantMoved(moved, 'name1', only('description'), undefined)).toBe(false);
    expect(defendantMoved(moved, 'name1', only('sFirstName'), { stagedId: 'name2' })).toBe(false);
    expect(defendantMoved(stored, 'name1', only('sFirstName'), undefined)).toBe(false);
  });
});

describe('the officer, vehicle, offense, state form fields and flags in the save body', () => {
  const loaded = citationValues(stored, zone);
  const body = (values: CitationFormValues, latest: Citation, ...fields: (keyof CitationFormValues)[]) =>
    toUpdateCitationRequest(values, latest, only(...fields), { zone, modes }, 'v7');

  it('sends a changed field as typed and every other field of its part as the newest read has it', () => {
    // Another user changed the make and the zone meanwhile; this user changed the plate and the speed.
    const latest = {
      ...stored,
      vehicle: { ...stored.vehicle, make: 'Chevrolet' },
      offenseDetails: { ...stored.offenseDetails, zoneMph: 40 },
    } as Citation;
    const b = body({ ...loaded, vPlateNumber: 'XYZ9876', fSpeed: '62' }, latest, 'vPlateNumber', 'fSpeed');
    expect(b.vehicle).toEqual({ ...latest.vehicle, plateNumber: 'XYZ9876' });
    expect(b.offenseDetails).toMatchObject({
      speedMph: 62,
      zoneMph: 40,
      // An untouched appearance goes back exactly as read, so it keeps its zone; the affidavit as the date the save takes.
      courtAppearanceDateTime: '2026-12-15T09:00:00',
      affidavitSignedDate: '2026-11-20',
      receiptNumber: 'R-9',
    });
    // The parts not touched as read.
    expect(b.officerProfile).toEqual({ ...stored.officerProfile });
    expect(b.texasDetails).toEqual({ docketNumber: 'D-1', pageNumber: '3' });
    expect(b.violationFlags).toBeNull();
  });

  it('clears one field to null and keeps the rest; deletes a part only when every field of it is blank', () => {
    const one = body({ ...loaded, vColor: '' }, stored, 'vColor');
    expect(one.vehicle).toEqual({ ...stored.vehicle, color: null });
    const allBlank = {
      ...loaded,
      vPlateNumber: '',
      vPlateStateId: '',
      vPlateYear: '',
      vModelYear: '',
      vMake: '',
      vStyle: '',
      vColor: '',
      vCommercial: false,
      vHazmat: false,
    };
    expect(
      body(allBlank, stored, 'vPlateNumber', 'vPlateStateId', 'vPlateYear', 'vModelYear', 'vMake', 'vStyle', 'vColor')
        .vehicle,
    ).toBeNull();
    // Only the commercial box left ticked keeps the vehicle.
    expect(body({ ...allBlank, vCommercial: true }, stored, 'vPlateNumber', 'vCommercial').vehicle).toMatchObject({
      plateNumber: null,
      isCommercial: true,
    });
    const noDocket = body({ ...loaded, tDocket: '', tPage: '' }, stored, 'tDocket', 'tPage');
    expect(noDocket.texasDetails).toBeNull();
  });

  it('builds a part the record does not have yet from what is typed', () => {
    const bare = { ...stored, vehicle: null, officerProfile: null, offenseDetails: null } as Citation;
    const values = { ...citationValues(bare, zone), vMake: 'Ford', oName: 'Ofc. Lee', fAppearance: '2027-01-05T08:30' };
    const b = body(values, bare, 'vMake', 'oName', 'fAppearance');
    expect(b.vehicle).toEqual({
      plateNumber: null,
      plateStateId: null,
      plateYear: null,
      modelYear: null,
      make: 'Ford',
      style: null,
      color: null,
      isCommercial: false,
      carriesHazardousMaterial: false,
    });
    expect(b.officerProfile).toEqual({
      sourceNameId: null,
      sourceNameRecordNumber: null,
      officerName: 'Ofc. Lee',
      title: null,
      badgeOrIdentifier: null,
      unitNumber: null,
    });
    // A changed appearance is the time on the clock as typed; the save's entry zone (the agency's) goes with it.
    expect(b.offenseDetails).toMatchObject({ courtAppearanceDateTime: '2027-01-05T08:30:00', speedMph: null });
    expect(b.entryTimeZoneId).toBe(zone);
  });

  it('sends a cleared court appearance as null, and a changed affidavit date as typed', () => {
    const b = body(
      { ...loaded, fAppearance: '', fAffidavitDate: '2026-11-21' },
      stored,
      'fAppearance',
      'fAffidavitDate',
    );
    expect(b.offenseDetails).toMatchObject({
      courtAppearanceDateTime: null,
      courtAppearanceLocationId: 'court-loc',
      affidavitSignedDate: '2026-11-21',
    });
  });

  it('sends the officer’s name record and its number together, and clears both', () => {
    const chosen = body(
      { ...loaded, oSourceNameId: 'name7', oSourceNameRecordNumber: '20007' },
      stored,
      'oSourceNameId',
      'oSourceNameRecordNumber',
    );
    expect(chosen.officerProfile).toMatchObject({
      sourceNameId: 'name7',
      sourceNameRecordNumber: 20007,
      officerName: 'Ofc. Chen',
    });
    const linked = {
      ...stored,
      officerProfile: { ...stored.officerProfile, sourceNameId: 'name7', sourceNameRecordNumber: 20007 },
    } as Citation;
    const cleared = body(
      { ...citationValues(linked, zone), oSourceNameId: '', oSourceNameRecordNumber: '' },
      linked,
      'oSourceNameId',
      'oSourceNameRecordNumber',
    );
    expect(cleared.officerProfile).toMatchObject({ sourceNameId: null, sourceNameRecordNumber: null });
    // A title changed alone keeps the name record as the newest read has it.
    expect(body({ ...loaded, oTitle: 'Sgt.' }, linked, 'oTitle').officerProfile).toMatchObject({
      sourceNameId: 'name7',
      sourceNameRecordNumber: 20007,
      title: 'Sgt.',
    });
  });

  it('removes the officer when every text is blank, though a name record is still held', () => {
    const linked = {
      ...stored,
      officerProfile: { ...stored.officerProfile, sourceNameId: 'name7', sourceNameRecordNumber: 20007 },
    } as Citation;
    const values = { ...citationValues(linked, zone), oName: '', oTitle: '', oBadge: '', oUnit: '' };
    expect(body(values, linked, 'oName', 'oTitle', 'oBadge', 'oUnit').officerProfile).toBeNull();
  });

  it('sends the hand-ticked flags once changed, never a charge’s, and null (kept) otherwise', () => {
    const withCharge = {
      ...stored,
      violationFlags: [
        { key: 'UnableToStop', source: 'Manual', sourceChargeLinkId: null },
        { key: 'Rain', source: 'Charge', sourceChargeLinkId: 'link1' },
      ],
    } as Citation;
    expect(manualFlags(withCharge)).toEqual(['UnableToStop']);
    expect(citationValues(withCharge, zone).violationFlags).toBe('UnableToStop');
    const b = body(
      { ...citationValues(withCharge, zone), violationFlags: 'Night,UnableToStop' },
      withCharge,
      'violationFlags',
    );
    expect(b.violationFlags).toEqual(['Night', 'UnableToStop']);
    // Every box unticked: an empty list removes the hand-ticked ones (the charge's stay: the server's).
    expect(body({ ...loaded, violationFlags: '' }, withCharge, 'violationFlags').violationFlags).toEqual([]);
    expect(body(loaded, withCharge).violationFlags).toBeNull();
  });

  it('trims typed text, as the classic page does, so no stray space goes on the printed citation', () => {
    const b = body(
      { ...loaded, vPlateNumber: ' ABC123 ', oName: ' Ofc. Chen ', oTitle: 'Sgt ', fSection: '  ' },
      stored,
      'vPlateNumber',
      'oName',
      'oTitle',
      'fSection',
    );
    expect(b.vehicle?.plateNumber).toBe('ABC123');
    expect(b.officerProfile).toMatchObject({ officerName: 'Ofc. Chen', title: 'Sgt' });
    expect(b.offenseDetails?.violationSection).toBeNull();
  });

  it('sends no demand for an earlier hearing where the state’s law gives it no effect', () => {
    const demanded = {
      ...stored,
      offenseDetails: { ...stored.offenseDetails, defendantDemandedEarlierHearing: true },
    } as Citation;
    const values = { ...citationValues(demanded, zone), fReceipt: 'R-10' };
    const where = (earlierHearingWaives: boolean) =>
      toUpdateCitationRequest(values, demanded, only('fReceipt'), { zone, modes, earlierHearingWaives }, 'v7')
        .offenseDetails?.defendantDemandedEarlierHearing;
    expect(where(true)).toBe(true);
    expect(where(false)).toBe(false);
  });

  it('puts the server’s errors on the parts’ fields', () => {
    expect(citationServerFields['officername']).toBe('oName');
    expect(citationServerFields['speedmph']).toBe('fSpeed');
    expect(citationServerFields['courtappearancedatetime']).toBe('fAppearance');
    expect(citationServerFields['platestateid']).toBe('vPlateStateId');
    expect(citationServerFields['docketnumber']).toBe('tDocket');
    expect(citationServerFields['violationflags']).toBe('violationFlags');
  });
});

describe('the citation form rules', () => {
  const ctx = (over: Partial<Parameters<typeof citationFormSchema>[0]> = {}) => ({
    zone,
    modes,
    now,
    courtRequired: false,
    timeUnknown: false,
    isIssued: false,
    reasonRequired: true,
    loaded: { issueDate: '2026-11-20T14:05', issueDateChoice: undefined },
    ...over,
  });
  const errors = (schema: ReturnType<typeof citationFormSchema>, v: CitationFormValues) => {
    const r = schema.safeParse(v);
    return r.success ? {} : Object.fromEntries(r.error.issues.map((i) => [String(i.path[0]), i.message]));
  };
  const base = citationValues(stored, zone);

  it('refuses a blank number on an issued citation and a missing court where the agency requires one', () => {
    expect(
      errors(citationFormSchema(ctx({ isIssued: true, courtRequired: true })), {
        ...base,
        citationNum: ' ',
        courtId: '',
        correctionReason: 'Number and court',
      }),
    ).toEqual({
      citationNum: 'An issued citation keeps its citation number.',
      courtId: 'Court is required.',
    });
  });

  it('asks why an issued citation is corrected while the agency requires it, and never on one not yet issued', () => {
    const typed = (correctionReason: string) => ({ ...base, correctionReason });
    expect(errors(citationFormSchema(ctx({ isIssued: true })), typed('  '))).toEqual({
      correctionReason: 'Say why you are correcting this issued citation.',
    });
    expect(errors(citationFormSchema(ctx({ isIssued: true })), typed('Wrong court'))).toEqual({});
    // The setting off: the reason may be left blank, but not too long.
    expect(errors(citationFormSchema(ctx({ isIssued: true, reasonRequired: false })), typed(''))).toEqual({});
    expect(errors(citationFormSchema(ctx({ isIssued: true, reasonRequired: false })), typed('x'.repeat(501)))).toEqual({
      correctionReason: "The reason can't be longer than 500 characters.",
    });
    // Trimmed, as the server stores it.
    expect(errors(citationFormSchema(ctx({ isIssued: true })), typed(` ${'x'.repeat(500)} `))).toEqual({});
    expect(errors(citationFormSchema(ctx({ isIssued: false })), typed(''))).toEqual({});
  });

  it('checks the parts’ widths, whole-number speeds and years, and the officer’s name once any officer field is filled', () => {
    expect(
      errors(citationFormSchema(ctx()), {
        ...base,
        vPlateNumber: 'X'.repeat(21),
        fSpeed: '-5',
        fZone: '35.5',
        vPlateYear: '26a',
        tPage: 'P'.repeat(26),
      }),
    ).toEqual({
      vPlateNumber: 'Must be 20 characters or fewer.',
      tPage: 'Must be 25 characters or fewer.',
      fSpeed: 'Enter the speed as a whole number, 0 or more.',
      fZone: 'Enter the zone’s limit as a whole number, 0 or more.',
      vPlateYear: 'Enter the year as a number, such as 2026.',
    });
    expect(errors(citationFormSchema(ctx()), { ...base, oName: ' ' })).toEqual({ oName: officerNameRequiredMessage });
    // A name record alone is not an officer field typed: the officer is removed, not refused.
    expect(
      errors(citationFormSchema(ctx()), {
        ...base,
        oName: '',
        oTitle: '',
        oBadge: '',
        oUnit: '',
        oSourceNameId: 'name7',
        oSourceNameRecordNumber: '20007',
      }),
    ).toEqual({});
    // No officer at all is not a missing name.
    expect(
      errors(citationFormSchema(ctx()), {
        ...base,
        oName: '',
        oTitle: '',
        oBadge: '',
        oUnit: '',
        oSourceNameId: '',
        oSourceNameRecordNumber: '',
      }),
    ).toEqual({});
    expect(errors(citationFormSchema(ctx()), { ...base, fSpeed: '0', fZone: '' })).toEqual({});
  });

  it('refuses a typed time in the future, but not the untouched stored one', () => {
    expect(errors(citationFormSchema(ctx()), { ...base, issueDate: '2026-11-30T09:00' })).toEqual({
      issueDate: 'Issue time cannot be in the future.',
    });
    // Untouched: not checked again, as the server does not check it again.
    expect(errors(citationFormSchema(ctx({ now: Date.UTC(2026, 0, 1) })), base)).toEqual({});
  });

  it('asks which of a repeated hour and refuses a skipped one', () => {
    expect(errors(citationFormSchema(ctx()), { ...base, issueDate: '2026-11-01T01:30' })).toEqual({
      issueDateChoice: 'Choose which of the two times you mean.',
    });
    expect(errors(citationFormSchema(ctx()), { ...base, issueDate: '2026-03-08T02:30' }).issueDate).toMatch(
      /does not exist in America\/Chicago/,
    );
  });

  it('checks the snapshot only once it is edited, and accepts the masked SSN kept', () => {
    const loadedSnapshot = loadedSnapshotOf(base);
    // A stored value the save would not send never stops it.
    const odd = { ...base, sHeight: '0' };
    expect(errors(citationFormSchema(ctx({ loadedSnapshot: loadedSnapshotOf(odd) })), odd)).toEqual({});
    expect(base.sSsn).toBe('***-**-1234');
    expect(errors(citationFormSchema(ctx({ loadedSnapshot })), { ...base, sFirstName: 'Ana' })).toEqual({});
    expect(
      errors(citationFormSchema(ctx({ loadedSnapshot })), {
        ...base,
        sLastOrBusinessName: ' ',
        sWeightLbs: '2000',
        sSsnMode: 'replace',
        sSsn: '12-345',
      }),
    ).toEqual({
      sLastOrBusinessName: 'Enter the last or business name.',
      sWeightLbs: 'Weight must be a whole number from 1 to 1000.',
      sSsn: 'Enter the SSN as 123-45-6789, or leave it blank.',
    });
  });

  it('shows a date of birth after the stored date of death on the date of birth, the field on this screen', () => {
    const dead = { ...base, sDateOfBirth: '1980-01-01', sDeceasedDate: '2020-01-01' };
    const loadedSnapshot = loadedSnapshotOf(dead);
    expect(errors(citationFormSchema(ctx({ loadedSnapshot })), { ...dead, sDateOfBirth: '2021-01-01' })).toEqual({
      sDateOfBirth: 'Date of death must not be before the date of birth.',
    });
    expect(citationServerFields.deceaseddate).toBe('sDateOfBirth');
  });

  it('leaves an empty time alone on a citation whose time is unknown', () => {
    expect(
      errors(citationFormSchema(ctx({ timeUnknown: true, loaded: { issueDate: '', issueDateChoice: undefined } })), {
        ...base,
        issueDate: '',
      }),
    ).toEqual({});
  });
});

describe('a new citation', () => {
  const schema = newCitationSchema({ zone, modes, now });
  const defaults = newCitationDefaults(zone, now);

  it('starts now on the agency clock and never asks for the court: a new citation is pending, and the screen warns', () => {
    expect(defaults.issueDate).toBe('2026-11-29T12:00');
    expect(schema.safeParse(defaults).success).toBe(true);
  });

  it('asks for a defendant only where the role can choose one', () => {
    const ready = { ...defaults, courtId: 'court1' };
    const asks = newCitationSchema({ zone, modes, now, defendantRequired: true });
    expect(asks.safeParse(ready).error?.issues.map((i) => i.message)).toEqual(['Choose the defendant.']);
    expect(asks.safeParse({ ...ready, defendantNameId: 'name1' }).success).toBe(true);
    expect(schema.safeParse(ready).success).toBe(true);
  });

  it('compares a date-only issue date with today, and sends it as a date with the time unknown', () => {
    const tomorrow = { ...defaults, courtId: 'court1', timeUnknown: true, issueDate: '2026-11-30' };
    expect(schema.safeParse(tomorrow).error?.issues.map((i) => i.message)).toEqual([
      'Issue time cannot be in the future.',
    ]);
    const today = { ...tomorrow, issueDate: '2026-11-29' };
    expect(schema.safeParse(today).success).toBe(true);
    expect(toCreateCitationRequest(today, { incidents: [], chargeIds: [] }, zone, modes)).toMatchObject({
      issueDate: '2026-11-29T00:00:00',
      issueTimeUnknown: true,
      issueDateChoice: null,
    });
  });

  it('sends everything the create takes, blanks as null, incidents by record number', () => {
    const v = { ...defaults, courtId: 'court1', defendantNameId: 'name1', citationNum: '  ', description: 'Speeding' };
    expect(
      toCreateCitationRequest(
        v,
        { incidents: [{ id: 'i1', recordNumber: 10123, incidentNum: '26-000123' }], chargeIds: ['ch1'] },
        zone,
        modes,
      ),
    ).toEqual({
      issueDate: '2026-11-29T12:00:00',
      issueTimeUnknown: false,
      issueDateChoice: null,
      entryTimeZoneId: zone,
      citationNum: null,
      description: 'Speeding',
      defendantNameId: 'name1',
      courtId: 'court1',
      locationId: null,
      incidentRecordNumbers: [10123],
      chargeIds: ['ch1'],
      fromMotorVehicleStop: null,
    });
  });

  it('keeps the court and place for "Create and start another"', () => {
    expect(newCitationDefaults(zone, now, { courtId: 'court1', locationId: 'loc1' })).toMatchObject({
      courtId: 'court1',
      locationId: 'loc1',
      description: '',
      defendantNameId: '',
    });
  });
});
