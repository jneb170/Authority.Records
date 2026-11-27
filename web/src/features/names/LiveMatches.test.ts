import { describe, expect, it } from 'vitest';
import { matchRequest } from './LiveMatches';
import { emptyValues } from './nameForm';

describe('matchRequest', () => {
  const base = { ...emptyValues(), lastOrBusinessName: 'Nguyen', firstName: 'Daniel', primaryPhone: '972-555-0100' };

  it('waits for two letters of the name', () => {
    expect(matchRequest({ ...base, lastOrBusinessName: 'N' })).toBeUndefined();
    expect(matchRequest({ ...base, lastOrBusinessName: "O'" })).toBeUndefined();
    expect(matchRequest(base)).toMatchObject({ lastOrBusinessName: 'Nguyen', firstName: 'Daniel', maxResults: 10 });
  });

  it('sends the SSN only once it has nine digits', () => {
    expect(matchRequest({ ...base, ssn: '123-45' })?.socialSecurityNumber).toBeNull();
    expect(matchRequest({ ...base, ssn: '123-45-6789' })?.socialSecurityNumber).toBe('123-45-6789');
  });

  it('sends no person-only values for a business, but keeps the phone', () => {
    expect(matchRequest({ ...base, nameType: 'Business', driversLicenseNumber: 'D123' })).toMatchObject({
      nameType: 'Business',
      firstName: null,
      driversLicenseNumber: null,
      phone: '972-555-0100',
      isUnidentified: false,
    });
  });
});
