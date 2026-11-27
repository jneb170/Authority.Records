import { describe, expect, it } from 'vitest';
import type { PropertyItem } from './api';
import {
  barrelLengthOf,
  emptyValues,
  isMatchable,
  looksLikeNumber,
  matchRequest,
  normalizeNumber,
  propertyFormSchema,
  propertyServerFields,
  toCreateRequest,
  toDetailsInput,
  valuesOf,
  type PropertyFormValues,
} from './propertyForm';

const laptop: PropertyFormValues = {
  ...emptyValues(),
  propertyDescriptionCode: '07',
  isIdentifiable: 'yes',
  make: 'Dell',
  model: 'Latitude 5440',
  serialNumber: '7HXQ-2T3',
};

const stored: PropertyItem = {
  id: 'p1',
  recordNumber: 30001,
  propertyDescriptionCode: '07',
  propertyDescriptionLabel: 'Computer hardware/software',
  isIdentifiable: true,
  articleTypeCode: null,
  articleTypeLabel: null,
  make: 'Dell',
  model: 'Latitude 5440',
  serialNumberState: 'Known',
  serialNumber: '7HXQ2T3',
  serialNumberNormalized: '7HXQ2T3',
  ownerAppliedNumber: null,
  color: 'BLK',
  size: null,
  description: 'Black laptop.',
  gunTypeCode: null,
  gunTypeLabel: null,
  gunMakeCode: null,
  gunMakeLabel: null,
  caliber: null,
  barrelLength: null,
  finish: null,
  importer: null,
  isLocked: false,
  lockedByUserId: null,
  enteredByYourAgency: true,
  createdBy: 'u1',
  createdAtUtc: '2026-11-20T10:00:00',
  vehicleId: null,
  vehicle: null,
  vehicleWithheld: false,
};

const issues = (v: PropertyFormValues) => {
  const r = propertyFormSchema.safeParse(v);
  return r.success ? {} : Object.fromEntries(r.error.issues.map((i) => [i.path.join('.'), i.message]));
};

describe('numbers as the index compares them', () => {
  it('keeps upper case letters and digits only', () => {
    expect(normalizeNumber(' 7hxq-2t3 ')).toBe('7HXQ2T3');
    expect(normalizeNumber('--')).toBeUndefined();
    expect(isMatchable('7h-x')).toBe(false);
    expect(isMatchable('7hxq')).toBe(true);
  });

  it('holds back list filter text that looks like a serial, and lets models and sizes through', () => {
    for (const t of ['7HXQ2T3', '1FTEW1E50KFA12345', 'serial SN-884-221']) expect(looksLikeNumber(t), t).toBe(true);
    for (const t of ['Latitude 5440', 'F-150', '14-inch', 'iPhone15', 'black laptop bag', ''])
      expect(looksLikeNumber(t), t).toBe(false);
  });
});

describe('the property form', () => {
  it('needs a description and the identifiable answer: nothing defaults it', () => {
    const e = issues({ ...emptyValues(), serialNumberState: 'None' });
    expect(e.propertyDescriptionCode).toBe('Choose a property description.');
    expect(e.isIdentifiable).toBe('Say whether the item can be told apart from others like it.');
  });

  it('asks for the serial while its state is Known, and refuses one without a letter or digit', () => {
    expect(issues({ ...laptop, serialNumber: '' }).serialNumber).toMatch(/Enter the serial number/);
    expect(issues({ ...laptop, serialNumber: '---' }).serialNumber).toMatch(/Enter the serial number/);
    expect(issues({ ...laptop, serialNumberState: 'Unknown', serialNumber: '' })).toEqual({});
  });

  it('keeps an item with a number identifiable', () => {
    expect(issues({ ...laptop, isIdentifiable: 'no' }).isIdentifiable).toMatch(/can be told apart/);
    expect(
      issues({
        ...laptop,
        serialNumberState: 'None',
        serialNumber: '',
        ownerAppliedNumber: 'TX-DL 123',
        isIdentifiable: 'no',
      }).isIdentifiable,
    ).toMatch(/can be told apart/);
    expect(issues({ ...laptop, serialNumberState: 'None', serialNumber: '', isIdentifiable: 'no' })).toEqual({});
  });

  it('checks the column sizes and the firearm formats', () => {
    const gun = { ...laptop, propertyDescriptionCode: '13' };
    expect(issues({ ...laptop, serialNumber: 'A'.repeat(31) }).serialNumber).toMatch(/30 letters and digits/);
    expect(issues({ ...laptop, make: 'x'.repeat(51) }).make).toMatch(/50 characters/);
    expect(issues({ ...gun, caliber: '9mm' }).caliber).toMatch(/digits only/);
    expect(issues({ ...gun, barrelLength: '0' }).barrelLength).toMatch(/over 0/);
    expect(issues({ ...gun, barrelLength: '100' }).barrelLength).toMatch(/no more than 99.9/);
    expect(issues({ ...gun, barrelLength: 'long' }).barrelLength).toMatch(/number of inches/);
    expect(issues({ ...gun, finish: 'x'.repeat(51) }).finish).toMatch(/50 characters/);
    expect(barrelLengthOf('4.25')).toBe(4.3);
  });

  it('never blocks a save on a field it does not show: firearm fields off code 13, the serial off Known', () => {
    // The firearm card shows for firearms (13) only; values typed before the description changed are not checked.
    expect(issues({ ...laptop, caliber: '9mm', barrelLength: 'long', finish: 'x'.repeat(51) })).toEqual({});
    // The serial field shows only while its state is Known.
    expect(issues({ ...laptop, serialNumberState: 'Unknown', serialNumber: 'A'.repeat(41) })).toEqual({});
    expect(issues({ ...laptop, serialNumberState: 'None', serialNumber: '---' })).toEqual({});
  });

  it('puts the server’s errors on their fields', () => {
    expect(propertyServerFields.serialnumber).toBe('serialNumber');
    expect(propertyServerFields.guntypecode).toBe('gunTypeCode');
    expect(propertyServerFields.isidentifiable).toBe('isIdentifiable');
  });
});

describe('the request bodies', () => {
  it('always sends isIdentifiable, the serial only while Known, and no firearm fields off code 13', () => {
    const body = toDetailsInput({ ...laptop, caliber: '9', serialNumberState: 'Unknown' });
    expect(body.isIdentifiable).toBe(true);
    expect(body.serialNumberState).toBe('Unknown');
    expect(body.serialNumber).toBeNull();
    expect(body.caliber).toBeNull();
    expect(toDetailsInput({ ...laptop, isIdentifiable: 'no' }).isIdentifiable).toBe(false);
  });

  it('sends the firearm fields on firearms (13)', () => {
    const gun = toDetailsInput({ ...laptop, propertyDescriptionCode: '13', caliber: '9', barrelLength: '4.5' });
    expect(gun.caliber).toBe('9');
    expect(gun.barrelLength).toBe(4.5);
  });

  it('sends the fields the user did not touch as the newest read has them', () => {
    const latest = { ...stored, color: 'SIL', description: 'Changed by someone else.' };
    const body = toDetailsInput({ ...valuesOf(stored), model: 'Latitude 7440' }, latest, (f) => f === 'model');
    expect(body.model).toBe('Latitude 7440');
    expect(body.color).toBe('SIL');
    expect(body.description).toBe('Changed by someone else.');
    expect(body.serialNumber).toBe('7HXQ2T3');
    expect(body.isIdentifiable).toBe(true);
  });

  it('sends back the vehicle record the newest read names, and none on a create', () => {
    const latest = { ...stored, propertyDescriptionCode: '37', vehicleId: 'v1' };
    expect(
      toDetailsInput({ ...valuesOf(latest), description: 'Pickup' }, latest, (f) => f === 'description').vehicleId,
    ).toBe('v1');
    expect(toDetailsInput(laptop).vehicleId).toBeNull();
  });

  it('names the reviewed candidates and the reason on a create past the duplicate check', () => {
    expect(
      toCreateRequest(laptop, { reviewedMatchItemIds: ['a', 'b'], notDuplicateReason: 'Different colour' }),
    ).toMatchObject({
      reviewedMatchItemIds: ['a', 'b'],
      notDuplicateReason: 'Different colour',
    });
    expect(toCreateRequest(laptop).reviewedMatchItemIds).toBeNull();
  });

  it('searches before create only once there is a number of four letters and digits', () => {
    expect(matchRequest({ ...laptop, serialNumber: '7HX' })).toBeUndefined();
    expect(matchRequest(laptop)).toEqual({
      serialNumber: '7HXQ-2T3',
      ownerAppliedNumber: null,
      make: 'Dell',
      gunMakeCode: null,
      propertyDescriptionCode: '07',
    });
    // A serial typed and then switched to None is not searched.
    expect(matchRequest({ ...laptop, serialNumberState: 'None' })).toBeUndefined();
    expect(
      matchRequest({ ...laptop, serialNumberState: 'None', ownerAppliedNumber: 'TX DL 4321' })?.ownerAppliedNumber,
    ).toBe('TX DL 4321');
  });
});
