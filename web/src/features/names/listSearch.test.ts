import { describe, expect, it } from 'vitest';
import { nameListSearch, newNameSearch, seedLastName, withDefaults } from './listSearch';
import { looksLikeIdentifier } from './nameDisplay';

describe('the name search in the URL', () => {
  it('defaults to the newest names, 50 a page', () => {
    expect(withDefaults(nameListSearch.parse({}))).toMatchObject({ sort: 'num', desc: true, page: 1, size: 50 });
  });

  it('drops a bad value instead of failing the page', () => {
    const s = nameListSearch.parse({ type: 'Robot', sex: 'not-a-guid', ageMin: 300, dobFrom: '12/03/1990', size: 7 });
    expect(s).toEqual({});
  });

  it('keeps the search as text, digits included (business names have them)', () => {
    expect(nameListSearch.parse({ q: '7-Eleven' }).q).toBe('7-Eleven');
    expect(nameListSearch.parse({ q: 66 }).q).toBe('66');
  });

  it('has no identifier parameter: an SSN or licence in the URL is dropped', () => {
    const s = nameListSearch.parse({ ssn: '123-45-6789', license: 'D1234567' }) as Record<string, unknown>;
    expect(s.ssn).toBeUndefined();
    expect(s.license).toBeUndefined();
  });
});

describe('the new-name seed in the URL', () => {
  it('carries a name fragment and descriptors, and drops an identifier-shaped name', () => {
    expect(newNameSearch.parse({ last: 'Carter', type: 'Person', dob: '1994-03-12' })).toEqual({
      last: 'Carter',
      type: 'Person',
      dob: '1994-03-12',
    });
    expect(newNameSearch.parse({ last: '123-45-6789' }).last).toBeUndefined();
    expect(newNameSearch.parse({ last: 'D1234567' }).last).toBeUndefined();
    expect((newNameSearch.parse({ ssn: '123456789' }) as Record<string, unknown>).ssn).toBeUndefined();
  });
});

describe('seedLastName', () => {
  it('takes the last name from "Last, First" for a person, and keeps a business name whole', () => {
    expect(seedLastName('Smith, John', undefined)).toBe('Smith');
    expect(seedLastName('  Carter ', 'Person')).toBe('Carter');
    expect(seedLastName('Quick Stop, LLC', 'Business')).toBe('Quick Stop, LLC');
    expect(seedLastName(', John', undefined)).toBeUndefined();
  });
});

describe('looksLikeIdentifier', () => {
  it('lets names with digits through and stops identifier shapes', () => {
    for (const name of [
      '7-Eleven',
      'Route 66 Diner',
      'A1 Towing',
      'Studio 54',
      'Studio 54 100',
      'Unit 5 Apt 1234 Towing',
      "O'Brien",
    ])
      expect(looksLikeIdentifier(name)).toBe(false);
    for (const id of ['123-45-6789', '123 45 6789', '123456789', 'D1234567'])
      expect(looksLikeIdentifier(id)).toBe(true);
  });
});
