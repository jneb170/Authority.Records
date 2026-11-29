import { describe, expect, it } from 'vitest';
import { cleanFilters, hasFilters, noFilters, propertyListSearch, withDefaults } from './listSearch';

describe('the property list in the URL', () => {
  it('defaults to the newest items, 50 a page, identifiable only', () => {
    expect(withDefaults(propertyListSearch.parse({}))).toEqual({
      sort: 'num',
      desc: true,
      page: 1,
      size: 50,
    });
  });

  it('drops a bad value instead of failing the page', () => {
    const s = propertyListSearch.parse({ sort: 'serial', page: 0, size: 7, all: 'yes', make: 'x'.repeat(51) });
    expect(s).toEqual({});
  });

  it('keeps a description code as two digits, whether the router wrote it as text or someone typed a number', () => {
    expect(propertyListSearch.parse({ code: '07' }).code).toBe('07');
    expect(propertyListSearch.parse({ code: 7 }).code).toBe('07');
    expect(propertyListSearch.parse({ code: 13 }).code).toBe('13');
    expect(propertyListSearch.parse({ code: 'x'.repeat(11) }).code).toBeUndefined();
  });

  it('keeps text filters as text, digits included', () => {
    expect(propertyListSearch.parse({ model: 150 }).model).toBe('150');
    expect(propertyListSearch.parse({ q: 'black laptop bag' }).q).toBe('black laptop bag');
  });

  it('has no serial or owner-applied number parameter: one in the URL is dropped', () => {
    const s = propertyListSearch.parse({ serial: '7HXQ2T3', serialNumber: '7HXQ2T3', oan: 'TX123' }) as Record<
      string,
      unknown
    >;
    expect(s.serial).toBeUndefined();
    expect(s.serialNumber).toBeUndefined();
    expect(s.oan).toBeUndefined();
  });
});

describe('the filters', () => {
  it('trims text, drops blanks, and leaves the identifiable-only default out of the URL', () => {
    expect(cleanFilters({ code: '07', make: '  Dell ', model: '   ', q: '', article: undefined, all: false })).toEqual({
      code: '07',
      make: 'Dell',
      model: undefined,
      q: undefined,
      article: undefined,
      all: undefined,
    });
    expect(cleanFilters({ ...noFilters, all: true }).all).toBe(true);
  });

  it('says whether anything is filtered', () => {
    expect(hasFilters(noFilters)).toBe(false);
    expect(hasFilters({ ...noFilters, all: true })).toBe(true);
    expect(hasFilters({ ...noFilters, make: 'Ford' })).toBe(true);
  });
});
