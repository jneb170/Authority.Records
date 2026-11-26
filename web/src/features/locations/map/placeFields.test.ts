import { formatCoordinates, placeFields } from './placeFields';

const v = (prefix: string, codes: string[]) => codes.map((c) => ({ id: `${prefix}-${c}`, value: c }));
const lists = {
  directions: v('dir', ['N', 'S', 'E', 'W', 'NW']),
  streetTypes: v('type', ['St', 'Ave', 'Pkwy']),
  states: v('state', ['TX', 'OK']),
  countries: v('country', ['US']),
};
const c = (types: string[], longText: string, shortText = longText) => ({ types, longText, shortText });

describe('a place picked on the map', () => {
  it('fills the address fields, splitting the street and matching state and country by code', () => {
    const fields = placeFields(
      {
        components: [
          c(['street_number'], '3001'),
          c(['route'], 'East Plano Parkway', 'E Plano Pkwy'),
          c(['subpremise'], '400'),
          c(['locality', 'political'], 'Plano'),
          c(['administrative_area_level_1', 'political'], 'Texas', 'TX'),
          c(['postal_code'], '75074'),
          c(['country', 'political'], 'United States', 'US'),
        ],
        lat: 33.0198456,
        lng: -96.6988771,
        formattedAddress: '3001 E Plano Pkwy #400, Plano, TX 75074, USA',
      },
      lists,
    );
    expect(fields).toEqual({
      streetNumber: '3001',
      aptSuite: '400',
      city: 'Plano',
      zip: '75074',
      stateId: 'state-TX',
      countryId: 'country-US',
      address: '3001 E Plano Pkwy #400, Plano, TX 75074, USA',
      coordinates: '33.019846, -96.698877',
      streetAddress: 'Plano',
      preDirectionId: 'dir-E',
      streetTypeId: 'type-Pkwy',
      postDirectionId: '',
    });
  });

  it('clears a direction or street type the picked street does not have', () => {
    expect(placeFields({ components: [c(['route'], 'Elm Avenue')] }, lists)).toEqual({
      streetAddress: 'Elm',
      preDirectionId: '',
      streetTypeId: 'type-Ave',
      postDirectionId: '',
    });
  });

  it('leaves out what Google does not return, so those fields keep their values', () => {
    expect(placeFields({ components: [c(['postal_code'], '75074')], lat: 1, lng: 2 }, lists)).toEqual({
      zip: '75074',
      coordinates: formatCoordinates(1, 2),
    });
  });

  it('leaves a state the agency has no item for unset rather than guessing', () => {
    expect(placeFields({ components: [c(['administrative_area_level_1'], 'Kansas', 'KS')] }, lists)).toEqual({});
  });
});
