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

  it('keeps a name and drops anything with digits, which would be an identifier', () => {
    expect(nameListSearch.parse({ q: "O'Brien" }).q).toBe("O'Brien");
    expect(nameListSearch.parse({ q: 1234 }).q).toBeUndefined();
    expect(nameListSearch.parse({ q: '123-45-6789' }).q).toBeUndefined();
  });

  it('has no identifier parameter: an SSN or licence in the URL is dropped', () => {
    const s = nameListSearch.parse({ ssn: '123-45-6789', license: 'D1234567' }) as Record<string, unknown>;
    expect(s.ssn).toBeUndefined();
    expect(s.license).toBeUndefined();
  });
});
