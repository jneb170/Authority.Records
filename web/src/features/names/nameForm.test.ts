import { describe, expect, it } from 'vitest';
import type { Name } from './api';
import {
  emptyValues,
  nameFormResolver,
  nameFormSchema,
  toCreateRequest,
  toNameCase,
  toUpdateRequest,
  valuesOf,
} from './nameForm';

const stored = {
  id: '11111111-1111-4111-8111-111111111111',
  recordNumber: 10000,
  jurisdictionId: 'j',
  agencyId: 'a',
  nameType: 'Person',
  lastOrBusinessName: 'Carter',
  firstName: 'Marcus',
  middleName: 'James',
  dateOfBirth: '1994-03-12T00:00:00',
  heightInches: 71,
  weightLbs: 180,
  sexId: 'sex-from-another-agency',
  socialSecurityNumber: '***-**-6789',
  primaryLocationId: 'loc-1',
  secondaryLocationId: null,
  fingerprintClassification: 'po12',
  isLocked: false,
  lockedByUserId: null,
  createdBy: 'u',
  modifiedBy: null,
  createdAtUtc: '2026-01-01T00:00:00',
  updatedAtUtc: '2026-01-01T00:00:00',
} as unknown as Name;

describe('toUpdateRequest', () => {
  it('sends an untouched record back exactly as loaded', () => {
    const body = toUpdateRequest(valuesOf(stored), stored);
    expect(body).toMatchObject({
      nameType: 'Person',
      lastOrBusinessName: 'Carter',
      firstName: 'Marcus',
      dateOfBirth: '1994-03-12',
      heightInches: 71,
      weightLbs: 180,
      // A value the agency's list does not hold is kept, not cleared.
      sexId: 'sex-from-another-agency',
      // The masked SSN goes back, so the API keeps the stored number.
      socialSecurityNumber: '***-**-6789',
      primaryLocationId: 'loc-1',
      secondaryLocationId: null,
      reviewedMatchNameIds: null,
      notDuplicateReason: null,
    });
  });

  it('sends a licence number in capitals even when Save came before the field was left', () => {
    const body = toUpdateRequest({ ...valuesOf(stored), driversLicenseNumber: ' ab12345 ' }, stored);
    expect(body.driversLicenseNumber).toBe('AB12345');
  });

  it('keeps what someone else changed in a field this user did not touch', () => {
    // Loaded before the lock lapsed; meanwhile another user saved a new phone and weight.
    const loaded = valuesOf(stored);
    const latest = { ...stored, primaryPhone: '972-555-0199', weightLbs: 190 } as Name;
    const values = { ...loaded, middleName: 'J' };
    const changed = (f: string) => f === 'middleName';
    const body = toUpdateRequest(values, latest, undefined, changed);
    expect(body.middleName).toBe('J');
    expect(body.primaryPhone).toBe('972-555-0199');
    expect(body.weightLbs).toBe(190);
    // Untouched: the SSN stays the stored one (masked), the height as stored.
    expect(body.socialSecurityNumber).toBe('***-**-6789');
    expect(body.heightInches).toBe(71);
  });

  it('shows a stored height as 5\'11", and counts either SSN control as editing the whole value', () => {
    expect(valuesOf(stored).height).toBe('5\'11"');
    const values = { ...valuesOf(stored), height: '6-0', ssnReplace: true, ssn: '' };
    const body = toUpdateRequest(values, stored, undefined, (f) => f === 'height' || f === 'ssnReplace');
    expect(body.heightInches).toBe(72);
    expect(body.socialSecurityNumber).toBeNull();
  });

  it('sends a replaced SSN, or null when the replacement is left empty', () => {
    const values = { ...valuesOf(stored), ssnReplace: true, ssn: '123-45-6789' };
    expect(toUpdateRequest(values, stored).socialSecurityNumber).toBe('123-45-6789');
    expect(toUpdateRequest({ ...values, ssn: '' }, stored).socialSecurityNumber).toBeNull();
  });

  it('sends a proposed update’s SSN as its masked value with the proposal’s id, and the stored one otherwise', () => {
    const values = {
      ...valuesOf(stored),
      ssnReplace: true,
      ssn: '',
      ssnProposalId: 'proposal-1',
      ssnProposalMasked: '***-**-4321',
    };
    // Only the proposal's id was marked changed: the SSN's parts are one value.
    const body = toUpdateRequest(values, stored, undefined, (f) => f === 'ssnProposalId');
    expect(body.socialSecurityNumber).toBe('***-**-4321');
    expect(body.socialSecurityNumberProposalId).toBe('proposal-1');
    // Not applied (nothing about the SSN changed): the stored number is kept, and no proposal is named.
    const kept = toUpdateRequest(values, stored, undefined, () => false);
    expect(kept.socialSecurityNumber).toBe('***-**-6789');
    expect(kept.socialSecurityNumberProposalId).toBeNull();
    // A business holds no SSN: neither is sent.
    const business = toUpdateRequest({ ...values, nameType: 'Business' }, stored);
    expect(business.socialSecurityNumber).toBeNull();
    expect(business.socialSecurityNumberProposalId).toBeNull();
  });

  it('sends the addresses chosen, cleared as null, and an address this user did not touch as the newest read has it', () => {
    const latest = { ...stored, secondaryLocationId: 'loc-9' } as Name;
    const values = { ...valuesOf(stored), primaryLocationId: 'loc-2', secondaryLocationId: '' };
    const onlyPrimary = toUpdateRequest(values, latest, undefined, (f) => f === 'primaryLocationId');
    expect(onlyPrimary.primaryLocationId).toBe('loc-2');
    // Someone else set the secondary meanwhile; this user did not touch it.
    expect(onlyPrimary.secondaryLocationId).toBe('loc-9');
    const both = toUpdateRequest(values, latest);
    expect(both.secondaryLocationId).toBeNull();
    // A business keeps its addresses.
    expect(toUpdateRequest({ ...values, nameType: 'Business' }, latest).primaryLocationId).toBe('loc-2');
  });

  it('turns a height as typed into inches', () => {
    const values = { ...valuesOf(stored), height: '510' };
    expect(toUpdateRequest(values, stored).heightInches).toBe(70);
    expect(toUpdateRequest({ ...values, height: '70' }, stored).heightInches).toBe(70);
    expect(toUpdateRequest({ ...values, height: "6'" }, stored).heightInches).toBe(72);
    expect(toUpdateRequest({ ...values, height: ' ' }, stored).heightInches).toBeNull();
  });

  it('clears the person-only details for a business', () => {
    const body = toUpdateRequest({ ...valuesOf(stored), nameType: 'Business' }, stored);
    expect(body).toMatchObject({
      nameType: 'Business',
      firstName: null,
      dateOfBirth: null,
      heightInches: null,
      sexId: null,
      socialSecurityNumber: null,
      fingerprintClassification: null,
      isCitizen: false,
    });
  });

  it('upper-cases the fingerprint class and carries the duplicate review', () => {
    const body = toUpdateRequest(valuesOf(stored), stored, { reviewedMatchNameIds: ['x'], notDuplicateReason: 'Twin' });
    expect(body.fingerprintClassification).toBe('PO12');
    expect(body.reviewedMatchNameIds).toEqual(['x']);
    expect(body.notDuplicateReason).toBe('Twin');
  });
});

describe('toCreateRequest', () => {
  it('starts as a person with nothing but what was typed', () => {
    const body = toCreateRequest({ ...emptyValues(), lastOrBusinessName: 'Nguyen' });
    expect(body).toMatchObject({
      nameType: 'Person',
      lastOrBusinessName: 'Nguyen',
      firstName: null,
      socialSecurityNumber: null,
    });
  });
});

describe('nameFormSchema', () => {
  const schema = nameFormSchema('2026-11-26');
  const check = (change: Partial<ReturnType<typeof valuesOf>>) =>
    schema.safeParse({ ...valuesOf(stored), ...change }).error?.issues.map((i) => i.path.join('.'));

  it('accepts the stored record', () => expect(check({})).toBeUndefined());
  it('requires a last or business name', () =>
    expect(check({ lastOrBusinessName: ' ' })).toEqual(['lastOrBusinessName']));
  it('refuses a date of birth after today in the agency', () =>
    expect(check({ dateOfBirth: '2026-11-27' })).toEqual(['dateOfBirth']));
  it('refuses a death before the birth', () => expect(check({ deceasedDate: '1990-01-01' })).toEqual(['deceasedDate']));
  it('refuses a height over 120 inches, or one not understood', () => {
    expect(check({ height: '10-1' })).toEqual(['height']);
    expect(check({ height: '5.10' })).toEqual(['height']);
    expect(check({ height: '511' })).toBeUndefined();
  });
  it('refuses a fingerprint class with punctuation', () =>
    expect(check({ fingerprintClassification: 'PO-12' })).toEqual(['fingerprintClassification']));
  it('checks only the shape of a new SSN', () => {
    expect(check({ ssnReplace: true, ssn: '12-345-6789' })).toEqual(['ssn']);
    expect(check({ ssnReplace: true, ssn: '123456789' })).toBeUndefined();
  });
});

describe('toNameCase', () => {
  it('matches NameCaseConverter', () => {
    expect(toNameCase('mcdonald')).toBe('McDonald');
    expect(toNameCase("O'BRIEN")).toBe("O'Brien");
    expect(toNameCase('macpherson')).toBe('MacPherson');
    expect(toNameCase('mack')).toBe('Mack');
    expect(toNameCase('smith-jones')).toBe('Smith-Jones');
    expect(toNameCase('  de  la cruz ')).toBe('De La Cruz');
    expect(toNameCase("d'angelo")).toBe("D'Angelo");
  });
});

describe('nameFormResolver', () => {
  const resolve = (values: ReturnType<typeof valuesOf>) =>
    nameFormResolver('2026-11-26')(values, undefined, { fields: {}, shouldUseNativeValidation: false });

  it('ignores a bad person-only value once the name is a business, since none is sent', async () => {
    const result = await resolve({
      ...valuesOf(stored),
      nameType: 'Business',
      weightLbs: '0',
      dateOfBirth: '2030-01-01',
    });
    expect(result.errors).toEqual({});
  });

  it('still checks what a business sends', async () => {
    const result = await resolve({
      ...valuesOf(stored),
      nameType: 'Business',
      lastOrBusinessName: ' ',
      weightLbs: '0',
    });
    expect(Object.keys(result.errors)).toEqual(['lastOrBusinessName']);
  });

  it('checks every field of a person', async () => {
    const result = await resolve({ ...valuesOf(stored), weightLbs: '0' });
    expect(Object.keys(result.errors)).toEqual(['weightLbs']);
  });
});
