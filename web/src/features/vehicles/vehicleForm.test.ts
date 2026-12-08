// The vehicle form's checks and request bodies: the server's rules said before sending, untouched fields sent back as
// the newest read has them, and the search before create sending nothing until there is a number to check.
import { describe, expect, it } from 'vitest';
import type { Vehicle } from './api';
import {
  emptyValues,
  matchRequest,
  pendingVinWarnings,
  plateIssues,
  toCreateRequest,
  toDetailsRequest,
  valuesOf,
  vehicleFormSchema,
  vinReasonIssue,
  type VehicleFormValues,
} from './vehicleForm';

const issues = (v: Partial<VehicleFormValues>) => {
  const r = vehicleFormSchema.safeParse({ ...emptyValues(), ...v });
  return r.success ? {} : Object.fromEntries(r.error.issues.map((i) => [String(i.path[0]), i.message]));
};

const stored = {
  id: 'v1',
  recordNumber: 7,
  vinState: 'Known',
  vin: '1HGCM82623A004352',
  vinWarnings: ['CHECK_DIGIT'],
  isIdentified: true,
  modelYear: 2003,
  makeCode: 'HOND',
  makeLabel: 'Honda',
  modelCode: null,
  model: 'Accord',
  styleCode: '4D',
  styleLabel: 'Sedan, 4 door',
  primaryColorCode: 'BLU',
  primaryColorLabel: 'Blue',
  secondaryColorCode: null,
  secondaryColorLabel: null,
  vehicleTypeCode: 'Automobile',
  vehicleTypeLabel: 'Automobile',
  ownerAppliedNumber: null,
  features: 'Dent in the rear bumper',
  plates: [],
  statusNotices: [],
  version: 'v1',
} as unknown as Vehicle;

describe('vehicleFormSchema', () => {
  it('asks for a VIN of 5 to 20 letters and digits while its state is Known, and nothing while Unknown', () => {
    expect(issues({ vin: '' }).vin).toMatch(/Enter the VIN/);
    expect(issues({ vin: 'AB-123' }).vin).toBeUndefined();
    expect(issues({ vin: 'AB-12' }).vin).toMatch(/5 to 20/);
    expect(issues({ vin: 'A'.repeat(21) }).vin).toMatch(/5 to 20/);
    expect(issues({ vinState: 'Unknown', vin: '' }).vin).toBeUndefined();
  });

  it('checks the model year, the model code, a second colour and an owner-applied number as the validator does', () => {
    const found = issues({
      vin: '1HGCM82633A004352',
      modelYear: '1899',
      modelCode: 'AB-',
      secondaryColorCode: 'WHI',
      ownerAppliedNumber: '---',
    });
    expect(found.modelYear).toMatch(/from 1900/);
    expect(found.modelCode).toMatch(/3 letters and digits/);
    expect(found.secondaryColorCode).toMatch(/needs a first colour/);
    expect(found.ownerAppliedNumber).toMatch(/at least one letter or digit/);
  });

  it('checks the first plate only once something of it is typed', () => {
    expect(issues({ vin: '1HGCM82633A004352' })).toEqual({});
    const found = issues({ vin: '1HGCM82633A004352', plateNumber: 'ABC123' });
    expect(found.plateStateCode).toMatch(/state/);
    expect(issues({ vin: '1HGCM82633A004352', plateNumber: 'ABC123', plateStateUnknown: true })).toEqual({});
    // A plate type or "does not expire" without a number is said, not dropped from the create.
    expect(issues({ vin: '1HGCM82633A004352', plateTypeCode: 'PC' }).plateNumber).toMatch(/plate number/);
    expect(issues({ vin: '1HGCM82633A004352', plateNonExpiring: true }).plateNumber).toMatch(/plate number/);
  });
});

describe('plateIssues', () => {
  it('refuses an empty or long plate, a missing state and an expiry year on a non-expiring plate', () => {
    const p = { number: '', stateCode: '', stateUnknown: false, expiryYear: '2027', nonExpiring: true };
    expect(Object.fromEntries(plateIssues(p))).toEqual({
      number: 'Enter the plate number.',
      stateCode: "Give the plate's state, or say it is unknown.",
      expiryYear: 'A non-expiring plate has no expiry year.',
    });
    expect(plateIssues({ ...p, number: 'ABCDEFGHIJK', stateCode: 'TX', nonExpiring: false })).toEqual([
      ['number', 'A plate number has 1 to 10 letters and digits.'],
    ]);
  });
});

describe('toDetailsRequest', () => {
  it('sends every field the contract has, blank as null, and the VIN only while it is Known', () => {
    const body = toDetailsRequest({ ...emptyValues(), vinState: 'Unknown', vin: 'IGNORED', model: '  Civic ' });
    expect(body).toMatchObject({ vinState: 'Unknown', vin: null, model: 'Civic', makeCode: null, modelYear: null });
  });

  it('sends a field the user did not edit as the newest read has it, not as the screen loaded it', () => {
    const loaded = valuesOf(stored);
    const newer = { ...stored, features: 'Dent repaired', primaryColorCode: 'RED' } as Vehicle;
    const body = toDetailsRequest({ ...loaded, model: 'Accord EX' }, newer, (f) => f === 'model');
    expect(body.model).toBe('Accord EX');
    expect(body.features).toBe('Dent repaired');
    expect(body.primaryColorCode).toBe('RED');
    expect(body.modelYear).toBe(2003);
  });
});

describe('VIN warnings on the form', () => {
  it('asks for a reason only for a new VIN that raises warnings: the stored one keeps its override', () => {
    expect(pendingVinWarnings({ vinState: 'Known', vin: '1hgcm-82623a004352' }, stored.vin)).toEqual([]);
    expect(pendingVinWarnings({ vinState: 'Known', vin: '1HGCM82623A004353' }, stored.vin)).toEqual(['CHECK_DIGIT']);
    expect(pendingVinWarnings({ vinState: 'Unknown', vin: 'X' }, null)).toEqual([]);
    const values = { ...emptyValues(), vin: 'ABC1234' };
    expect(vinReasonIssue(values)).toMatch(/why the VIN is right/);
    expect(vinReasonIssue({ ...values, vinOverrideReason: 'A 1972 trailer' })).toBeUndefined();
  });
});

describe('toCreateRequest', () => {
  it('sends the first plate only when one is typed, with its state or "state unknown"', () => {
    const none = toCreateRequest({ ...emptyValues(), vin: '1HGCM82633A004352' });
    expect(none.plate).toBeNull();
    const withPlate = toCreateRequest({
      ...emptyValues(),
      vin: '1HGCM82633A004352',
      plateNumber: 'abc 123',
      plateStateCode: 'TX',
      plateStateUnknown: true,
      plateExpiryYear: '2027',
    });
    expect(withPlate.plate).toMatchObject({ number: 'abc 123', stateCode: null, stateUnknown: true, expiryYear: 2027 });
  });

  it('sends the reviewed candidates and the reason after the duplicate check', () => {
    const body = toCreateRequest(
      { ...emptyValues(), vin: '1HGCM82633A004352' },
      { reviewedMatchVehicleIds: ['v9'], notDuplicateReason: 'A cloned VIN' },
    );
    expect(body.reviewedMatchVehicleIds).toEqual(['v9']);
    expect(body.notDuplicateReason).toBe('A cloned VIN');
  });
});

describe('matchRequest', () => {
  it('sends nothing until there is a VIN of five letters and digits or a plate or number of three', () => {
    expect(matchRequest({ ...emptyValues(), vin: '1HG', makeCode: 'HOND' })).toBeUndefined();
    expect(matchRequest({ ...emptyValues(), plateNumber: 'AB' })).toBeUndefined();
    expect(matchRequest({ ...emptyValues(), plateNumber: 'ab-1', plateStateCode: 'TX' })).toMatchObject({
      plateNumber: 'AB1',
      plateStateCode: 'TX',
      vin: null,
    });
    expect(matchRequest({ ...emptyValues(), vin: '1hgcm82633a004352', modelYear: '2003' })).toMatchObject({
      vin: '1HGCM82633A004352',
      modelYear: 2003,
      plateNumber: null,
    });
  });
});
