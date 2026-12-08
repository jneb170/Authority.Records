// The VIN rules the screens say while the user types, against the server's (VehicleNumbers, VinWarningCodes).
import { describe, expect, it } from 'vitest';
import {
  VinWarnings,
  acceptedWarningsText,
  hasValidCheckDigit,
  normalizeNumber,
  normalizeVin,
  vinWarningsFor,
} from './vin';

describe('normalizeVin', () => {
  it('keeps letters and digits only, upper-cased', () => {
    expect(normalizeVin(' 1hgcm-8263 3a004352 ')).toBe('1HGCM82633A004352');
    expect(normalizeVin(' - ')).toBeUndefined();
  });

  it('drops the leading I of a scanned VIN only when the 17 left pass the check digit (D22)', () => {
    expect(normalizeVin('I1HGCM82633A004352')).toBe('1HGCM82633A004352');
    // The 17 left fail the check digit: the I is part of what was typed, not a barcode prefix.
    expect(normalizeVin('I1HGCM82623A004352')).toBe('I1HGCM82623A004352');
  });
});

describe('hasValidCheckDigit', () => {
  it.each(['1M8GDM9AXKP042788', '11111111111111111', '1HGCM82633A004352', 'JH4KA7561PC008269'])('accepts %s', (vin) =>
    expect(hasValidCheckDigit(vin)).toBe(true),
  );

  it('refuses a misread character, a short VIN and one with I, O or Q', () => {
    expect(hasValidCheckDigit('1HGCM82623A004352')).toBe(false);
    expect(hasValidCheckDigit('1HGCM8263')).toBe(false);
    expect(hasValidCheckDigit('1HGCM82633AO04352')).toBe(false);
  });
});

describe('vinWarningsFor', () => {
  it('raises the server’s warnings in its order, one at a time', () => {
    expect(vinWarningsFor('1HGCM82633A004352')).toEqual([]);
    expect(vinWarningsFor('ABC1234')).toEqual([VinWarnings.length]);
    expect(vinWarningsFor('1HGCM82633AO04352')).toEqual([VinWarnings.lettersIoq]);
    expect(vinWarningsFor('1HGCM82623A004352')).toEqual([VinWarnings.checkDigit]);
  });

  it('says an accepted warning without the VIN', () => {
    const text = acceptedWarningsText([VinWarnings.checkDigit]) ?? '';
    expect(text).toContain('check digit');
    expect(text).toContain('Accepted by override');
    expect(acceptedWarningsText([])).toBeUndefined();
  });
});

describe('normalizeNumber', () => {
  it('reads a plate as NCIC takes it', () => {
    expect(normalizeNumber('abc-123 ')).toBe('ABC123');
  });
});
