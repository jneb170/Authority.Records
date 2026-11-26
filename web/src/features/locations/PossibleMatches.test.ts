import { matchQuery, rankMatches } from './PossibleMatches';
import { setCreatedNotice, takeCreatedNotice } from './createdNotice';

const directions = [{ id: 'dir-N', value: 'N' }];
const types = [{ id: 'type-Ave', value: 'Ave' }];
const q = (streetNumber: string, streetAddress: string, city: string) =>
  matchQuery({ streetNumber, streetAddress, city }, directions, types);

describe('the possible-match check', () => {
  it('waits for a street and a city', () => {
    expect(q('4521', '', 'Plano')).toBeNull();
    expect(q('4521', 'Maple', '  ')).toBeNull();
  });

  it('looks for the street name, with directions and the street type taken off, and keeps the number apart', () => {
    expect(q('4521', 'N Maple Avenue', ' Plano ')).toEqual({
      addressContains: 'Maple',
      city: 'Plano',
      streetNumber: '4521',
    });
    expect(q('', 'Maple Ave', 'Plano')).toEqual({ addressContains: 'Maple', city: 'Plano', streetNumber: '' });
  });

  it('finds a stored street name that keeps its direction and type: the search text is inside it', () => {
    // The server matches contains on the street name, or on "number street" as one string. A stored
    // "4521" / "N Maple Ave" must be found for the same address typed again.
    const search = q('4521', 'N Maple Ave', 'Plano')?.addressContains ?? '';
    expect('n maple ave').toContain(search.toLowerCase());
    expect('4521 n maple ave').toContain(search.toLowerCase());
  });

  it('keeps a street that is only a direction or a type as typed', () => {
    expect(q('', 'Ave', 'Plano')).toEqual({ addressContains: 'Ave', city: 'Plano', streetNumber: '' });
  });

  it('stays within the list filter lengths', () => {
    expect(q('1', 'x'.repeat(300), 'y'.repeat(150))).toEqual({
      addressContains: 'x'.repeat(200),
      city: 'y'.repeat(100),
      streetNumber: '1',
    });
  });

  it('lists the locations at the typed number first, keeping the server order otherwise', () => {
    const items = [
      { streetNumber: '100' },
      { streetNumber: '4521' },
      { streetNumber: null },
      { streetNumber: ' 4521 ' },
    ];
    expect(rankMatches(items, '4521').map((l) => l.streetNumber)).toEqual(['4521', ' 4521 ', '100', null]);
    expect(rankMatches(items, '')).toEqual(items);
  });
});

describe('the created notice', () => {
  it('is read once', () => {
    setCreatedNotice('a', 20021);
    expect(takeCreatedNotice('a')).toBe(20021);
    expect(takeCreatedNotice('a')).toBeUndefined();
  });
});
