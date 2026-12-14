import { matchQuery, mergeMatches } from './PossibleMatches';
import { matchStreet } from './streetName';
import { setCreatedNotice, takeCreatedNotice } from './notices';

const q = (streetNumber: string, streetAddress: string, city: string) =>
  matchQuery({ streetNumber, streetAddress, city });

/**
 * Whether the server (GetLocationsPageHandler) would return a stored location for a search: a contains, ignoring
 * case, on the street name or on "number street name".
 */
const serverFinds = (search: string, stored: { number: string; street: string }) => {
  const s = search.toLowerCase();
  return stored.street.toLowerCase().includes(s) || `${stored.number} ${stored.street}`.toLowerCase().includes(s);
};
const anySearchFinds = (query: ReturnType<typeof matchQuery>, stored: { number: string; street: string }) =>
  query !== null && [query.name, ...query.numbered].some((search) => serverFinds(search, stored));

describe('the possible-match check', () => {
  it('waits for a street and a city', () => {
    expect(q('4521', '', 'Plano')).toBeNull();
    expect(q('4521', 'Maple', '  ')).toBeNull();
  });

  it('searches the bare street name and, with a number, "number name" and "number direction name"', () => {
    expect(q('4521', 'N. Maple Avenue.', ' Plano ')).toEqual({
      city: 'Plano',
      name: 'Maple',
      streetNumber: '4521',
      numbered: ['4521 Maple', '4521 N Maple'],
    });
    expect(q('', 'Maple Ave', 'Plano')).toEqual({ city: 'Plano', name: 'Maple', streetNumber: '', numbered: [] });
  });

  // The same address typed any of these ways must find it stored any of these ways.
  const stored = [
    { number: '4521', street: 'N Maple Ave' }, // as typed into the form
    { number: '4521', street: 'Maple' }, // name with direction and type as picklist items (seeder, licence scan)
    { number: '4521', street: 'North Maple Avenue' },
  ];
  it.each(['N Maple Ave', 'Maple', 'N. Maple Ave.', 'North Maple Avenue', 'Maple Avenue'])(
    'typed "%s" finds the location however it was stored',
    (typed) => {
      for (const s of stored) expect(anySearchFinds(q('4521', typed, 'Plano'), s), s.street).toBe(true);
    },
  );

  it('reads a street named with a direction word as that name ("North Ave" is North)', () => {
    expect(matchStreet('North Ave')).toEqual({ name: 'North', withDirection: 'North' });
    expect(matchStreet('Northwest Highway')).toEqual({ name: 'Northwest', withDirection: 'Northwest' });
    expect(matchStreet('N NW')).toEqual({ name: 'NW', withDirection: 'N NW' });
    expect(anySearchFinds(q('1600', 'North Avenue', 'Plano'), { number: '1600', street: 'North' })).toBe(true);
  });

  it("takes off any street type and direction, whatever the agency's picklists hold", () => {
    expect(matchStreet('Oak Circle').name).toBe('Oak');
    expect(matchStreet('Oak Cir').name).toBe('Oak');
    expect(matchStreet('Oak Ave NW').name).toBe('Oak');
    expect(matchStreet('Oak Crescent').name).toBe('Oak Crescent');
  });

  it('stays within the list filter lengths', () => {
    const r = q('1', 'x'.repeat(300), 'y'.repeat(150));
    expect(r?.name).toHaveLength(200);
    expect(r?.city).toHaveLength(100);
    expect(r?.numbered.every((n) => n.length <= 200)).toBe(true);
  });

  it('lists the numbered searches first, then the street with the typed number first, each location once', () => {
    const l = (id: string, streetNumber: string | null) => ({ id, streetNumber });
    const merged = mergeMatches(
      [[l('a', '4521')], [l('a', '4521'), l('b', ' 4521 ')]],
      [l('c', '100'), l('d', '4521'), l('a', '4521'), l('e', null)],
      '4521',
    );
    expect(merged.map((m) => m.id)).toEqual(['a', 'b', 'd', 'c', 'e']);
    expect(mergeMatches([], [l('c', '100'), l('d', '4521')], '').map((m) => m.id)).toEqual(['c', 'd']);
  });
});

describe('the created notice', () => {
  it('is read once', () => {
    setCreatedNotice('a', 20021);
    expect(takeCreatedNotice('a')).toBe(20021);
    expect(takeCreatedNotice('a')).toBeUndefined();
  });
});
