// The cases of StreetParserTests.cs, plus the long-form directions.
import { parseStreet } from './parseStreet';

const directions = ['N', 'S', 'E', 'W', 'NW', 'NE', 'SE', 'SW'].map((v) => ({ id: `dir-${v}`, value: v }));
const types = ['St', 'Ave', 'Blvd', 'Dr', 'Rd', 'Ct', 'Ln', 'Way'].map((v) => ({ id: `type-${v}`, value: v }));
const parse = (route: string | null) => parseStreet(route, directions, types);

describe('parseStreet (StreetParser.cs)', () => {
  it.each([
    ['S Rigsbee Dr', { preDirectionId: 'dir-S', streetName: 'Rigsbee', streetTypeId: 'type-Dr' }],
    ['Oak Ave NW', { streetName: 'Oak', postDirectionId: 'dir-NW', streetTypeId: 'type-Ave' }],
    [
      'N Oak Ave NW',
      { preDirectionId: 'dir-N', streetName: 'Oak', postDirectionId: 'dir-NW', streetTypeId: 'type-Ave' },
    ],
    ['Elm', { streetName: 'Elm' }],
    ['Main St', { streetName: 'Main', streetTypeId: 'type-St' }],
    ['E Park Boulevard', { preDirectionId: 'dir-E', streetName: 'Park', streetTypeId: 'type-Blvd' }],
    ['Maple Avenue', { streetName: 'Maple', streetTypeId: 'type-Ave' }],
    ['N', { preDirectionId: 'dir-N' }],
    ['St', { streetTypeId: 'type-St' }],
    ['Oak NW', { streetName: 'Oak', postDirectionId: 'dir-NW' }],
    ['N NW', { preDirectionId: 'dir-N', streetName: 'NW' }],
    [
      'N Martin Luther King Blvd',
      { preDirectionId: 'dir-N', streetName: 'Martin Luther King', streetTypeId: 'type-Blvd' },
    ],
    ['Oak Crescent', { streetName: 'Oak Crescent' }],
    // Not in StreetParserTests: a street named with a direction word.
    ['North Ave', { streetName: 'North', streetTypeId: 'type-Ave' }],
    ['South Boulevard', { streetName: 'South', streetTypeId: 'type-Blvd' }],
  ])('%s', (route, expected) => {
    expect(parse(route)).toEqual(expected);
  });

  it('returns nothing for a blank or missing route', () => {
    expect(parse(null)).toEqual({});
    expect(parse('   ')).toEqual({});
  });

  it('reads long-form directions and ignores case', () => {
    expect(parse('north maple avenue southwest')).toEqual({
      preDirectionId: 'dir-N',
      streetName: 'maple',
      postDirectionId: 'dir-SW',
      streetTypeId: 'type-Ave',
    });
  });
});
