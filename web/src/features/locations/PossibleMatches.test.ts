import { matchQuery } from './PossibleMatches';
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

  it('looks for "number street", with directions and the street type taken off the name', () => {
    expect(q('4521', 'N Maple Avenue', ' Plano ')).toEqual({ addressContains: '4521 Maple', city: 'Plano' });
    expect(q('', 'Maple Ave', 'Plano')).toEqual({ addressContains: 'Maple', city: 'Plano' });
  });

  it('keeps a street that is only a direction or a type as typed', () => {
    expect(q('', 'Ave', 'Plano')).toEqual({ addressContains: 'Ave', city: 'Plano' });
  });

  it('stays within the list filter lengths', () => {
    expect(q('1', 'x'.repeat(300), 'y'.repeat(150))).toEqual({
      addressContains: `1 ${'x'.repeat(198)}`,
      city: 'y'.repeat(100),
    });
  });
});

describe('the created notice', () => {
  it('is read once', () => {
    setCreatedNotice('a', 20021);
    expect(takeCreatedNotice('a')).toBe(20021);
    expect(takeCreatedNotice('a')).toBeUndefined();
  });
});
