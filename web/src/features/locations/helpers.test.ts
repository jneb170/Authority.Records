import { cityLine, streetLine, streetWithUnit } from './address';
import { inactiveItemLabel, picklistLabel, picklistOptions } from './PicklistField';
import { locationListSearch, readLocationTyped, withDefaults } from './listSearch';

describe('address lines', () => {
  it('uses the server street line, else number and street name', () => {
    expect(streetLine({ streetLine: '4521 N Maple Ave', streetNumber: '4521', streetAddress: 'Maple' })).toBe(
      '4521 N Maple Ave',
    );
    expect(streetLine({ streetLine: null, streetNumber: '4521', streetAddress: 'Maple' })).toBe('4521 Maple');
    expect(streetLine({ streetLine: '', streetNumber: null, streetAddress: 'Maple' })).toBe('Maple');
  });

  it('writes the city line and the unit without empty parts', () => {
    expect(cityLine({ city: 'Plano', zip: '75074' }, 'TX')).toBe('Plano, TX 75074');
    expect(cityLine({ city: 'Plano', zip: null })).toBe('Plano');
    expect(
      streetWithUnit({
        streetLine: '1 Main St',
        streetNumber: '1',
        streetAddress: 'Main',
        unitType: 'APT',
        aptSuite: '4',
      }),
    ).toBe('1 Main St, APT 4');
    expect(
      streetWithUnit({
        streetLine: '1 Main St',
        streetNumber: '1',
        streetAddress: 'Main',
        unitType: null,
        aptSuite: '4',
      }),
    ).toBe('1 Main St, 4');
  });
});

describe('picklist values', () => {
  const items = [{ id: 'n', label: 'N' }];

  it('keeps a retired item as an option, so a save sends it back unchanged', () => {
    expect(picklistOptions(items, 'gone').map((o) => o.label)).toEqual(['Not set', 'N', inactiveItemLabel]);
    expect(picklistOptions(items, 'n').map((o) => o.label)).toEqual(['Not set', 'N']);
    expect(picklistOptions(items, '').map((o) => o.label)).toEqual(['Not set', 'N']);
  });

  it('reads the label, "Not in your agency\'s list" for a retired one and a dash for none', () => {
    expect(picklistLabel(items, 'n')).toBe('N');
    expect(picklistLabel(items, 'gone')).toBe(inactiveItemLabel);
    expect(picklistLabel(items, '')).toBe('—');
    expect(picklistLabel(undefined, 'n')).toBe('…');
  });

  it("names an item outside the agency's list by its jurisdiction label when the API gives one", () => {
    expect(picklistLabel(items, 'gone', { gone: 'Ter' })).toBe("Ter (not in your agency's list)");
    expect(picklistOptions(items, 'gone', { gone: 'Ter' }).at(-1)).toEqual({
      id: 'gone',
      label: "Ter (not in your agency's list)",
    });
  });
});

describe('list search parameters', () => {
  it('defaults to the newest record first, 50 a page', () => {
    expect(withDefaults(locationListSearch.parse({}))).toEqual({ sort: 'num', desc: true, page: 1, size: 50 });
  });

  it('keeps the typed address filters out of the URL: they live in the history entry', () => {
    const typed = { q: '100 Main', city: 'Plano', zip: '75074', place: 'City Hall' };
    expect(locationListSearch.parse(typed)).toEqual({});
    expect(readLocationTyped(typed)).toEqual(typed);
  });

  it('drops a typed filter longer than the server accepts rather than fail the list', () => {
    const typed = readLocationTyped({ q: 'x'.repeat(201), city: 'Plano', zip: '12345678901' });
    expect(withDefaults({ ...locationListSearch.parse({}), ...typed })).toEqual({
      city: 'Plano',
      sort: 'num',
      desc: true,
      page: 1,
      size: 50,
    });
  });

  it('drops bad values and keeps numbers typed into text filters as text', () => {
    const s = locationListSearch.parse({ state: 'TX', sort: 'nope', page: 0, size: 7 });
    const typed = readLocationTyped({ q: 4521, zip: 75074 });
    expect(withDefaults({ ...s, ...typed })).toEqual({
      q: '4521',
      zip: '75074',
      sort: 'num',
      desc: true,
      page: 1,
      size: 50,
    });
  });
});
