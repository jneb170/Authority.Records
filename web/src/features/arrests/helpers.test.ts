import { describe, expect, it } from 'vitest';
import { arrestListSearch, readArrestTyped, statusOptions, withDefaults } from './listSearch';
import { identifierNotSearched, looksLikeIdentifier, looksLikeSsn, safeNameTerm } from './searchTerm';
import { ageOn, formatWallClock, formatWallDate, toWallInput } from './wallClock';

describe('the arrest list in the URL', () => {
  it('defaults to the newest arrests, 50 a page', () => {
    expect(withDefaults(arrestListSearch.parse({}))).toMatchObject({ sort: 'num', desc: true, page: 1, size: 50 });
  });

  it('drops a bad value instead of failing the page', () => {
    expect(arrestListSearch.parse({ from: '11/20/2026', sort: 'photo', size: 7, page: 0 })).toEqual({});
  });

  it('never keeps the suspect name in the address: it lives in the history entry, and an identifier is never sent', () => {
    expect(arrestListSearch.parse({ q: 'Smith' })).not.toHaveProperty('q');
    expect(arrestListSearch.parse({ q: '123-45-6789' })).not.toHaveProperty('q');
    expect(safeNameTerm('Smith')).toBe('Smith');
    expect(safeNameTerm('123-45-6789')).toBeUndefined();
    expect(safeNameTerm('DL 4455667')).toBeUndefined();
  });

  it('reads back a kept suspect search as text, and drops one longer than the server allows', () => {
    expect(readArrestTyped({ q: 'Smith' }).q).toBe('Smith');
    expect(readArrestTyped({ q: 12345 }).q).toBe('12345');
    expect(readArrestTyped({ q: 'x'.repeat(101) }).q).toBeUndefined();
    expect(readArrestTyped(undefined)).toEqual({});
  });

  it('offers the four statuses, and a value from the URL as typed', () => {
    expect(statusOptions(undefined).map((o) => o.id)).toEqual(['', 'Draft', 'Open', 'Closed', 'Archived']);
    expect(statusOptions('open').map((o) => o.id)).toHaveLength(5);
    expect(statusOptions('clos').at(-1)).toEqual({ id: 'clos', label: 'Contains “clos”' });
  });
});

describe('identifier-shaped search terms', () => {
  it('spots an SSN with or without dashes, and long digit runs', () => {
    expect(looksLikeSsn('123-45-6789')).toBe(true);
    expect(looksLikeSsn('123 45 6789')).toBe(true);
    expect(looksLikeIdentifier('12345')).toBe(true);
    expect(looksLikeIdentifier('Smith 3rd')).toBe(false);
  });

  it('keeps back the start of an SSN typed with its separators, but not an incident number', () => {
    for (const partial of ['123-45', '123 45', '123-45-6', '123-45-67', '123 45 678', 'x 123-45-67'])
      expect(looksLikeSsn(partial), partial).toBe(true);
    for (const number of ['26-000111', '10045', 'INC-2026-0042', '1234-56'])
      expect(looksLikeSsn(number), number).toBe(false);
    // In a name search, four digits in all are already too many.
    expect(looksLikeIdentifier('12 34')).toBe(true);
    expect(looksLikeIdentifier('Doe 1 2 3')).toBe(false);
  });

  it('sends a name and nothing shaped like an identifier', () => {
    expect(safeNameTerm('  ')).toBeUndefined();
    expect(safeNameTerm('Garcia, Ana')).toBe('Garcia, Ana');
    expect(safeNameTerm('Garcia 123456789')).toBeUndefined();
    expect(identifierNotSearched).toMatch(/never searched/);
  });
});

describe('arrest times on the clock', () => {
  it('shows the time as it came, with its zone, in the agency clock', () => {
    expect(formatWallClock('2026-11-20T14:30:00', 'CST', '24h')).toBe('Nov 20, 2026, 14:30 CST');
    expect(formatWallClock('2026-11-20T14:30:00', 'CST', '12h')).toBe('Nov 20, 2026, 02:30 PM CST');
    expect(formatWallClock('2026-11-20T00:05:00', 'CST', '12h')).toBe('Nov 20, 2026, 12:05 AM CST');
    expect(formatWallClock('2026-11-20T00:00:00', 'CST', '24h', true)).toBe('Nov 20, 2026, time unknown');
  });

  it('never converts: a value with fractions or seconds reads as written', () => {
    expect(toWallInput('2026-11-01T01:30:00.0000000')).toBe('2026-11-01T01:30');
    expect(formatWallDate('2026-01-02')).toBe('Jan 2, 2026');
  });

  it('computes the age on the arrest date', () => {
    expect(ageOn('2000-11-21', '2026-11-20T10:00:00')).toBe(25);
    expect(ageOn('2000-11-20T00:00:00', '2026-11-20')).toBe(26);
    expect(ageOn(null, '2026-11-20')).toBeUndefined();
    expect(ageOn('2030-01-01', '2026-11-20')).toBeUndefined();
  });
});
