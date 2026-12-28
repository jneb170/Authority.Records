// The create form's organization rules (roadmap 1.13 PR 5a): what the agency requires (D18), the identifiers (D8, A5) and
// what the create and the search before create send, each mirroring the server's check it names.
import { describe, expect, it } from 'vitest';
import { matchRequest } from '../LiveMatches';
import {
  emptyIdentifier,
  emptyValues,
  formFieldOf,
  identifierErrors,
  nameFormResolver,
  organizationRequiredErrors,
  toCreateRequest,
  type NameFormValues,
} from '../nameForm';

const organization = (over: Partial<NameFormValues> = {}): NameFormValues => ({
  ...emptyValues(),
  nameType: 'Business',
  lastOrBusinessName: 'Walgreen Co.',
  ...over,
});
const resolve = (v: NameFormValues, required: string[]) =>
  nameFormResolver('2026-12-20', required)(v, undefined, { fields: {}, shouldUseNativeValidation: false } as never);

describe('what the agency requires of a new organization (D18, CreateNameHandler)', () => {
  it('asks only for what the setting names, in the server’s words', () => {
    const v = organization();
    expect(organizationRequiredErrors(v, [])).toEqual({});
    expect(organizationRequiredErrors(v, ['Type'])).toEqual({
      organizationType: 'This agency requires an organization’s type.',
    });
    expect(Object.keys(organizationRequiredErrors(v, ['Type', 'Premises', 'Phone']))).toEqual([
      'organizationType',
      'premisesLocationId',
      'primaryPhone',
    ]);
  });

  it('takes any one of the three phones', () => {
    expect(organizationRequiredErrors(organization({ otherPhone: '972-555-0100' }), ['Phone'])).toEqual({});
  });

  it('holds a person to none of it', async () => {
    const result = await resolve({ ...emptyValues(), lastOrBusinessName: 'Carter' }, ['Type', 'Premises', 'Phone']);
    expect(result.errors).toEqual({});
  });

  it('is checked by the form’s resolver for an organization', async () => {
    const result = await resolve(organization(), ['Type', 'Premises']);
    expect(Object.keys(result.errors).sort()).toEqual(['organizationType', 'premisesLocationId']);
    expect(
      (await resolve(organization({ organizationType: 'Business', premisesLocationId: 'loc' }), ['Type', 'Premises']))
        .errors,
    ).toEqual({});
  });
});

describe('identifiers (D8, A5; OrganizationFieldRules)', () => {
  it('leaves an empty entry out, and asks for the type and number of one begun', () => {
    expect(identifierErrors([emptyIdentifier()])).toEqual([{}]);
    expect(identifierErrors([{ ...emptyIdentifier(), issuingAuthority: 'Texas' }])).toEqual([
      { identifierTypeId: 'Identifier type is required.', value: 'Identifier number is required.' },
    ]);
  });

  it('refuses a number written as a Social Security number, and one too long', () => {
    const [ssn, long] = identifierErrors([
      { identifierTypeId: 't', value: '123-45-6789', issuingAuthority: '' },
      { identifierTypeId: 't', value: 'X'.repeat(51), issuingAuthority: '' },
    ]);
    expect(ssn?.value).toMatch(/never an organization’s identifier/);
    expect(long?.value).toMatch(/must not exceed 50/);
  });

  it('names the first entry that needs attention in the summary', async () => {
    const result = await resolve(
      organization({
        organizationType: 'Business',
        identifiers: [
          { identifierTypeId: 'fein', value: '75-1234567', issuingAuthority: '' },
          { identifierTypeId: '', value: '9', issuingAuthority: '' },
        ],
      }),
      ['Type'],
    );
    expect(result.errors).toEqual({ identifiers: { type: 'custom', message: 'Identifier 2 needs attention.' } });
  });

  it('puts the server’s identifier errors on the identifiers, and its other fields on theirs', () => {
    expect(formFieldOf('Identifiers[0].Value')).toBe('identifiers');
    expect(formFieldOf('OrganizationType')).toBe('organizationType');
    expect(formFieldOf('PremisesLocationId')).toBe('premisesLocationId');
    expect(formFieldOf('PrimaryPhone')).toBe('primaryPhone');
    expect(formFieldOf('Nothing')).toBeUndefined();
  });
});

describe('what a new organization sends', () => {
  const v = organization({
    organizationType: 'Business',
    premisesLocationId: 'loc-walgreens',
    identifiers: [{ identifierTypeId: 'fein', value: ' 75-1234567 ', issuingAuthority: ' IRS ' }, emptyIdentifier()],
  });

  it('sends the type, the premises, the entries typed in and the check', () => {
    expect(toCreateRequest(v)).toMatchObject({
      organizationType: 'Business',
      premisesLocationId: 'loc-walgreens',
      identifiers: [{ identifierTypeId: 'fein', value: '75-1234567', issuingAuthority: 'IRS' }],
      checkOrganizationFields: true,
    });
  });

  it('sends none of them for a person, though the form still holds them', () => {
    expect(toCreateRequest({ ...v, nameType: 'Person' })).toMatchObject({
      organizationType: null,
      premisesLocationId: null,
      identifiers: null,
    });
  });

  it('searches before create with the premises and complete identifiers only (D9)', () => {
    expect(matchRequest(v)).toMatchObject({
      locationId: 'loc-walgreens',
      identifiers: [{ identifierTypeId: 'fein', value: '75-1234567' }],
    });
    const half = { ...v, identifiers: [{ identifierTypeId: '', value: '75', issuingAuthority: '' }] };
    expect(matchRequest(half)?.identifiers).toBeNull();
    expect(matchRequest({ ...v, nameType: 'Person' })).toMatchObject({ locationId: null, identifiers: null });
  });
});
