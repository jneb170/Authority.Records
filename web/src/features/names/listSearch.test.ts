import { describe, expect, it } from 'vitest';
import { nameListSearch, withDefaults } from './listSearch';

describe('the name search in the URL', () => {
  it('defaults to the newest names, 50 a page', () => {
    expect(withDefaults(nameListSearch.parse({}))).toMatchObject({ sort: 'num', desc: true, page: 1, size: 50 });
  });

  it('drops a bad value instead of failing the page', () => {
    const s = nameListSearch.parse({ type: 'Robot', sex: 'not-a-guid', ageMin: 300, dobFrom: '12/03/1990', size: 7 });
    expect(s).toEqual({});
  });

  it('keeps a numeric search as text', () => {
    expect(nameListSearch.parse({ q: 1234 }).q).toBe('1234');
  });

  it('has no identifier parameter: an SSN or licence in the URL is dropped', () => {
    const s = nameListSearch.parse({ ssn: '123-45-6789', license: 'D1234567' }) as Record<string, unknown>;
    expect(s.ssn).toBeUndefined();
    expect(s.license).toBeUndefined();
  });
});
