import { pointText } from '../sections/point';
import { placeFields } from './placeFields';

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
          c(['administrative_area_level_2', 'political'], 'Collin County'),
          c(['administrative_area_level_1', 'political'], 'Texas', 'TX'),
          c(['postal_code'], '75074'),
          c(['country', 'political'], 'United States', 'US'),
        ],
        lat: 33.0198456,
        lng: -96.6988771,
        formattedAddress: '3001 E Plano Pkwy #400, Plano, TX 75074, USA',
        source: 'Geocoder',
        quality: 'Rooftop',
      },
      lists,
      'Address',
    );
    expect(fields).toEqual({
      streetNumber: '3001',
      unitType: '',
      aptSuite: '400',
      county: 'Collin',
      city: 'Plano',
      zip: '75074',
      stateId: 'state-TX',
      countryId: 'country-US',
      address: '3001 E Plano Pkwy #400, Plano, TX 75074, USA',
      latitude: '33.019846',
      longitude: '-96.698877',
      pointFrom: '33.019846,-96.698877',
      pointSource: 'Geocoder',
      pointQuality: 'Rooftop',
      streetAddress: 'Plano',
      preDirectionId: 'dir-E',
      streetTypeId: 'type-Pkwy',
      postDirectionId: '',
    });
  });

  it('names the point as the boxes hold it, however the seventh decimal rounds', () => {
    for (let i = 0; i < 200; i++) {
      const at = {
        lat: Number(`33.01${String(i).padStart(4, '0')}5`),
        lng: Number(`-96.69${String(i).padStart(4, '0')}5`),
      };
      const { latitude, longitude, pointFrom } = placeFields({ components: [], ...at }, lists, 'CoordinatesOnly');
      expect(pointFrom).toBe(pointText({ lat: Number(latitude), lng: Number(longitude) }));
    }
  });

  it("replaces the whole street: the old street's number, unit, direction and type do not stick to a new one", () => {
    // The form held "4521 N Main St, Apt 3"; a click on Elm Avenue returns the route only.
    expect(placeFields({ components: [c(['route'], 'Elm Avenue')] }, lists, 'Address')).toEqual({
      streetNumber: '',
      unitType: '',
      aptSuite: '',
      streetAddress: 'Elm',
      preDirectionId: '',
      streetTypeId: 'type-Ave',
      postDirectionId: '',
    });
  });

  it('never touches a picklist field whose list is unavailable (loading, or no picklist.read)', () => {
    const none = { directions: [], streetTypes: [], states: [], countries: [] };
    const fields = placeFields(
      {
        components: [
          c(['route'], 'East Plano Parkway'),
          c(['administrative_area_level_1'], 'Texas', 'TX'),
          c(['country'], 'United States', 'US'),
        ],
      },
      none,
      'Address',
    );
    expect(fields).toEqual({ streetNumber: '', unitType: '', aptSuite: '', streetAddress: 'East Plano Parkway' });
  });

  it('leaves out what Google does not return, so those fields keep their values', () => {
    expect(placeFields({ components: [c(['postal_code'], '75074')], lat: 1, lng: 2 }, lists, 'Address')).toEqual({
      zip: '75074',
      latitude: '1.000000',
      longitude: '2.000000',
      pointFrom: '1,2',
      pointSource: 'MapPin',
      pointQuality: '',
    });
  });

  it('leaves the state as it was when the agency has no item for the picked one, rather than guessing', () => {
    expect(placeFields({ components: [c(['administrative_area_level_1'], 'Kansas', 'KS')] }, lists, 'Address')).toEqual(
      {},
    );
  });

  it('gives an intersection its two streets from an intersection, and never one street of an address near it', () => {
    const area = [c(['locality'], 'Plano')];
    expect(
      placeFields({ components: [c(['intersection'], 'East 15th Street & K Avenue'), ...area] }, lists, 'Intersection'),
    ).toEqual({
      city: 'Plano',
      streetAddress: '15th',
      preDirectionId: 'dir-E',
      streetTypeId: 'type-St',
      postDirectionId: '',
      crossStreetName: 'K',
      crossPreDirectionId: '',
      crossStreetTypeId: 'type-Ave',
      crossPostDirectionId: '',
    });
    const near = [c(['street_number'], '909'), c(['route'], 'East 14th Street'), ...area];
    for (const kind of ['Intersection', 'DescribedPlace', 'CoordinatesOnly'] as const)
      expect(placeFields({ components: near, formattedAddress: '909 E 14th St' }, lists, kind), kind).toEqual({
        city: 'Plano',
      });
  });
});
