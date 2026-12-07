// The vehicle list's address and history state: a bad value falls back to its default, and the model, which is typed
// text, is read only from the history entry's state, never from the address (#342).
import { describe, expect, it } from 'vitest';
import { urlSearchWithout } from '../../components/typedSearch';
import {
  cleanFilters,
  hasFilters,
  readVehicleTyped,
  vehicleListSearch,
  vehicleTypedKeys,
  withDefaults,
  yearOf,
} from './listSearch';

describe('vehicleListSearch', () => {
  const read = urlSearchWithout(vehicleListSearch, vehicleTypedKeys);

  it('reads codes, years and the sort, and drops what is not valid', () => {
    expect(read({ make: 'HOND', yearFrom: 2003, sort: 'ModelYear', page: 0, size: 7 })).toMatchObject({
      make: 'HOND',
      yearFrom: 2003,
      sort: 'ModelYear',
      page: undefined,
      size: undefined,
    });
    expect(read({ sort: 'Vin' }).sort).toBeUndefined();
  });

  it('never reads the model from the address', () => {
    expect((read({ model: 'Civic' }) as Record<string, unknown>).model).toBeUndefined();
  });

  it('reads the model back from the history state, checked as the address is', () => {
    expect(readVehicleTyped({ model: 'Civic' })).toEqual({ model: 'Civic' });
    expect(readVehicleTyped({ model: 'x'.repeat(51) })).toEqual({ model: undefined });
    expect(readVehicleTyped(undefined)).toEqual({});
  });

  it('defaults to the newest record first, 50 a page', () => {
    expect(withDefaults({})).toEqual({ sort: 'RecordNumber', desc: true, page: 1, size: 50 });
  });
});

describe('filters', () => {
  it('trims text, leaves blank text out, and leaves the identified-only default out of the address', () => {
    expect(cleanFilters({ make: ' HOND ', model: '  ', all: false })).toEqual({
      make: 'HOND',
      style: undefined,
      color: undefined,
      type: undefined,
      yearFrom: undefined,
      yearTo: undefined,
      all: undefined,
      model: undefined,
    });
    expect(hasFilters({ yearFrom: 2001 })).toBe(true);
    expect(hasFilters({})).toBe(false);
  });

  it('reads a model year of four digits from 1900', () => {
    expect(yearOf(' 2003 ')).toBe(2003);
    expect(yearOf('03')).toBeUndefined();
    expect(yearOf('1899')).toBeUndefined();
    // A year the address would drop (listYears) is refused on the form, not lost.
    expect(yearOf('2201')).toBeUndefined();
  });
});
