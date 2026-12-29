import {
  kindHas,
  locationFormSchemaFor,
  locationLabels,
  locationServerFields,
  locationValues,
  matchRequest,
  needsNoName,
  notKept,
  toLocationRequest,
  toUpdateLocationRequest,
} from './locationForm';
import type { Location } from './api';
import { serverFieldKey } from '../../components/form';
import { locationKinds } from './sections/kind';
import { looksSwapped, pastedPair, pointProblems, sourceText, typedPoint } from './sections/point';
import { asIntersection, twoStreets } from './twoStreets';

const locationFormSchema = locationFormSchemaFor({ needsNoName: false });

const stored: Location = {
  id: '6f0c2f5e-0000-4000-8000-000000000001',
  recordNumber: 30001,
  jurisdictionId: '6f0c2f5e-0000-4000-8000-0000000000aa',
  streetNumber: '4521',
  preDirectionId: '6f0c2f5e-0000-4000-8000-0000000000d1',
  streetAddress: 'Maple',
  streetTypeId: '6f0c2f5e-0000-4000-8000-0000000000d2',
  postDirectionId: null,
  city: 'Plano',
  stateId: '6f0c2f5e-0000-4000-8000-0000000000d3',
  countryId: null,
  zip: '75074',
  aptSuite: null,
  legacyCoordinatesText: null,
  latitude: 33.0198,
  longitude: -96.6989,
  coordinateSource: 'Legacy',
  commonPlaceName: null,
  comments: 'Gate code with dispatch',
  address: null,
  isLocked: false,
  lockedByUserId: null,
  createdBy: '6f0c2f5e-0000-4000-8000-0000000000u1',
  modifiedBy: null,
  createdAtUtc: '2026-11-26T13:17:40.44',
  updatedAtUtc: '2026-11-26T13:17:40.44',
  streetLine: '4521 N Maple Ave',
};

describe('location form', () => {
  it('requires the street name and city, refusing blanks and spaces as the validators do', () => {
    const r = locationFormSchema.safeParse({ ...locationValues(), streetAddress: '   ', city: '' });
    expect(r.success).toBe(false);
    expect(r.error?.issues.map((i) => i.path[0]).sort()).toEqual(['city', 'streetAddress']);
  });

  it('limits each field to CreateLocationCommandValidator lengths', () => {
    const limits = {
      streetAddress: 200,
      city: 100,
      streetNumber: 20,
      zip: 10,
      aptSuite: 50,
      county: 100,
      placeDescription: 500,
      commonPlaceName: 250,
      comments: 500,
      address: 500,
    } as const;
    for (const [field, max] of Object.entries(limits)) {
      const base = { ...locationValues(stored) };
      expect(locationFormSchema.safeParse({ ...base, [field]: 'x'.repeat(max) }).success).toBe(true);
      const over = locationFormSchema.safeParse({ ...base, [field]: 'x'.repeat(max + 1) });
      expect(over.error?.issues.map((i) => i.path[0])).toEqual([field]);
    }
  });

  it('takes back a text shown with a name withheld, whose mark is longer than the name', () => {
    const shown = { ...locationValues(stored), comments: `[Withheld]${'x'.repeat(500)}` };
    expect(locationFormSchema.safeParse(shown).success).toBe(true);
    expect(locationFormSchema.safeParse({ ...shown, comments: `${shown.comments}x` }).success).toBe(false);
  });

  it('round-trips a stored location: what the user did not touch goes back as loaded, every field of it', () => {
    const body = toLocationRequest(locationValues(stored), stored, () => false);
    expect(body).toEqual({
      kind: 'Address',
      streetNumber: '4521',
      preDirectionId: stored.preDirectionId,
      streetAddress: 'Maple',
      streetTypeId: stored.streetTypeId,
      postDirectionId: null,
      unitType: null,
      aptSuite: null,
      crossPreDirectionId: null,
      crossStreetName: null,
      crossStreetTypeId: null,
      crossPostDirectionId: null,
      city: 'Plano',
      stateId: stored.stateId,
      zip: '75074',
      county: null,
      countryId: null,
      // Read from text before 1.12: taken back as that, for the same point only.
      latitude: 33.0198,
      longitude: -96.6989,
      coordinateSource: 'Legacy',
      coordinateAccuracyMeters: null,
      geocodeQuality: null,
      placeDescription: null,
      placeNames: [],
      premiseTypeCode: null,
      floors: null,
      address: null,
      comments: 'Gate code with dispatch',
    });
  });

  it('sends a changed blank or "not set" as null, and text as typed', () => {
    const body = toLocationRequest(
      { ...locationValues(stored), zip: '  ', preDirectionId: '', city: ' Plano ' },
      stored,
    );
    expect(body.zip).toBeNull();
    expect(body.preDirectionId).toBeNull();
    expect(body.city).toBe(' Plano ');
  });

  it('sends an untouched field exactly as stored, even one the form shows differently', () => {
    const odd = { ...stored, aptSuite: '', comments: '  spaced  ' };
    const body = toLocationRequest(locationValues(odd), odd, () => false);
    expect(body.aptSuite).toBe('');
    expect(body.comments).toBe('  spaced  ');
  });

  it('keeps what someone else saved in a field this user did not edit', () => {
    // Loaded with ZIP 75074; while this user's lock had lapsed, another user saved 75075. This user edited Comments.
    const values = { ...locationValues(stored), comments: 'Dog in the yard' };
    const latest = { ...stored, zip: '75075' };
    const body = toLocationRequest(values, latest, (f) => f === 'comments');
    expect(body.zip).toBe('75075');
    expect(body.comments).toBe('Dog in the yard');
    expect(body.city).toBe('Plano');
  });

  it('sends the version the edit began from, not the newest read, so a save over a newer one is refused', () => {
    const loaded = 'a1b2c3d4-0000-4000-8000-000000000001';
    const latest = { ...stored, zip: '75075', version: 'a1b2c3d4-0000-4000-8000-000000000002' };
    const body = toUpdateLocationRequest(locationValues(stored), latest, () => false, loaded);
    expect(body.expectedVersion).toBe(loaded);
    expect(body).toMatchObject({ streetAddress: 'Maple', zip: '75075' });
  });

  it('sends back what another client gave it, its other names and point source included', () => {
    const latest = {
      ...stored,
      kind: 'NamedPlace',
      county: 'Collin',
      unitType: 'STE',
      placeNames: ['City Hall', 'The Annex'],
      premiseTypeCode: '11',
      floors: 3,
      coordinateSource: 'Gps',
      coordinateAccuracyMeters: 8,
    };
    const body = toUpdateLocationRequest(
      { ...locationValues(latest), comments: 'Call first' },
      latest,
      (f) => f === 'comments',
      null,
    );
    expect(body).toMatchObject({
      kind: 'NamedPlace',
      county: 'Collin',
      unitType: 'STE',
      placeNames: ['City Hall', 'The Annex'],
      premiseTypeCode: '11',
      floors: 3,
      coordinateSource: 'Gps',
      coordinateAccuracyMeters: 8,
      comments: 'Call first',
      dismissUnreadCoordinates: false,
    });
  });

  it('takes the names one a line, the place name first', () => {
    const values = {
      ...locationValues(stored),
      commonPlaceName: 'Walgreens',
      otherNames: 'Walgreens on Park\n\n Old drugstore ',
    };
    expect(toLocationRequest(values).placeNames).toEqual(['Walgreens', 'Walgreens on Park', 'Old drugstore']);
    // Only the first was edited: the others are the newest read's.
    const latest = { ...stored, placeNames: ['Walgreens', 'Eckerd'] };
    expect(toLocationRequest(values, latest, (f) => f === 'commonPlaceName').placeNames).toEqual([
      'Walgreens',
      'Eckerd',
    ]);
  });

  it('builds a new location from the values alone', () => {
    const body = toLocationRequest({ ...locationValues(), streetAddress: 'Main', city: 'Plano', zip: '' });
    expect(body).toMatchObject({ streetAddress: 'Main', city: 'Plano', zip: null, stateId: null });
  });

  it('maps every validator property name onto a field with a label', () => {
    for (const name of [
      'StreetAddress',
      'City',
      'StreetNumber',
      'Zip',
      'AptSuite',
      'Kind',
      'CrossStreetName',
      'UnitType',
      'County',
      'Latitude',
      'Longitude',
      'CoordinateSource',
      'DismissUnreadCoordinates',
      'PlaceNames',
      'PlaceDescription',
      'PremiseTypeCode',
      'Floors',
      'CommonPlaceName',
      'Comments',
      'Address',
    ]) {
      const field = locationServerFields[serverFieldKey(name)];
      expect(field, name).toBeDefined();
      expect(field && locationLabels[field]).toBeTruthy();
    }
  });
});

describe('the kinds of location', () => {
  const refused = (values: Partial<ReturnType<typeof locationValues>>, nameless = false) =>
    locationFormSchemaFor({ needsNoName: nameless })
      .safeParse({ ...locationValues(), ...values })
      .error?.issues.map((i) => i.path[0]);

  it('asks for what each kind needs, as LocationRules.Check does', () => {
    expect(refused({ kind: 'Address' })).toEqual(['streetAddress', 'city']);
    expect(refused({ kind: 'Intersection' })).toEqual(['streetAddress', 'crossStreetName', 'city']);
    expect(refused({ kind: 'NamedPlace' })).toEqual(['commonPlaceName', 'city']);
    expect(refused({ kind: 'DescribedPlace' })).toEqual(['placeDescription', 'city']);
    expect(refused({ kind: 'CoordinatesOnly' })).toEqual(['latitude']);
    // A point stands in for the city where nobody knows it.
    const point = { latitude: '33.0198', longitude: '-96.6989' };
    expect(refused({ kind: 'DescribedPlace', placeDescription: 'Under the bridge', ...point })).toBeUndefined();
    expect(refused({ kind: 'NamedPlace', commonPlaceName: 'Haggard Park', ...point })).toBeUndefined();
    expect(refused({ kind: 'CoordinatesOnly', ...point })).toBeUndefined();
  });

  it('does not ask for a name that a named place came without, and says nothing of why', () => {
    const shown = { ...stored, kind: 'NamedPlace', placeNames: [], commonPlaceName: null };
    expect(needsNoName(shown)).toBe(true);
    expect(refused(locationValues(shown), true)).toBeUndefined();
    expect(needsNoName({ ...shown, placeNames: ['City Hall'] })).toBe(false);
    expect(needsNoName({ ...shown, kind: 'Address' })).toBe(false);
    expect(needsNoName(undefined)).toBe(false);
  });

  it('leaves out of the save what the kind does not have, and says so before it', () => {
    const values = { ...locationValues(stored), kind: 'Intersection' as const, crossStreetName: 'K', aptSuite: '4' };
    expect(notKept(values)).toEqual(['Street #', 'Apt / suite']);
    expect(toLocationRequest(values)).toMatchObject({
      kind: 'Intersection',
      streetNumber: null,
      aptSuite: null,
      address: null,
      crossStreetName: 'K',
    });
    // Whatever is typed in a field that the kind lost stays in the form, and the next kind has it again.
    expect(notKept({ ...values, kind: 'Address' })).toEqual(['Cross street name']);
    for (const { id } of locationKinds) expect(kindHas(id, 'city'), id).toBe(true);
  });

  it('drops the one-line address with the street it was the address of', () => {
    const values = {
      ...locationValues(stored),
      kind: 'CoordinatesOnly' as const,
      address: '4521 N Maple Ave, Plano, TX 75074',
    };
    expect(notKept(values)).toContain('Full address');
    expect(toLocationRequest(values, stored).address).toBeNull();
    // The server lets nobody take away words they are not shown.
    const withheld = { ...values, address: '4521 N Maple Ave, [Withheld], Plano' };
    expect(notKept(withheld)).not.toContain('Full address');
    expect(toLocationRequest(withheld).address).toBe('4521 N Maple Ave, [Withheld], Plano');
    // A point that never had a street keeps the line it was recorded with.
    const point = { ...values, streetNumber: '', preDirectionId: '', streetAddress: '', streetTypeId: '' };
    expect(notKept(point)).toEqual([]);
    expect(toLocationRequest(point).address).toBe('4521 N Maple Ave, Plano, TX 75074');
  });

  it('reads two streets typed in one box, and offers them as an intersection', () => {
    for (const typed of ['15th St & K Ave', '15th St / K Ave', '15th St and K Ave', '15th St at K Ave'])
      expect(twoStreets(typed), typed).toEqual(['15th St', 'K Ave']);
    for (const typed of ['Main', 'Anderson', '15th St &', 'A & B & C']) expect(twoStreets(typed), typed).toBeNull();
    const pick = (ids: string[]) => ids.map((value) => ({ id: value, value }));
    const lists = { directions: pick(['N', 'E']), streetTypes: pick(['St', 'Ave']) };
    expect(asIntersection({ ...locationValues(), streetAddress: 'E 15th St & K Ave' }, lists)).toMatchObject({
      kind: 'Intersection',
      preDirectionId: 'E',
      streetAddress: '15th',
      streetTypeId: 'St',
      crossStreetName: 'K',
      crossStreetTypeId: 'Ave',
    });
  });
});

describe('the point', () => {
  const at = (latitude: string, longitude: string) => ({ latitude, longitude });

  it('is two decimal numbers in range, or neither', () => {
    expect(typedPoint(at('33.0198', ' -96.6989 '))).toEqual({ lat: 33.0198, lng: -96.6989 });
    expect(pointProblems(at('', ' '))).toEqual([]);
    for (const [bad, field] of [
      [at('33.0198', ''), 'longitude'],
      [at('', '-96.6989'), 'latitude'],
      [at('33° 1.2', '-96.6989'), 'latitude'],
      [at('1e1', '-96.6989'), 'latitude'],
      [at('91', '0'), 'latitude'],
      [at('33', '181'), 'longitude'],
      [at('0', '-0.0'), 'latitude'],
    ] as const) {
      expect(pointProblems(bad).map((p) => p.field)).toEqual([field]);
      expect(typedPoint(bad)).toBeUndefined();
    }
  });

  it('is pasted as one text, and a swapped pair is noticed', () => {
    expect(pastedPair(' 33.0198, -96.6989 ')).toEqual(at('33.0198', '-96.6989'));
    expect(pastedPair('33.0198,-96.6989')).toEqual(at('33.0198', '-96.6989'));
    expect(pastedPair('33,-96')).toEqual(at('33', '-96'));
    expect(pastedPair('13.444,144.794')).toEqual(at('13.444', '144.794'));
    // The last three may be one number, with a comma typed for its decimal point.
    for (const no of ['33.0198', '33.0198 -96', 'a, b', undefined, '-96,6989', '33,0098', '33.0198,96'])
      expect(pastedPair(no)).toBeNull();
    expect(looksSwapped(at('-84.388', '33.749'))).toBe(true);
    expect(looksSwapped(at('13.444', '144.794'))).toBe(false);
    expect(looksSwapped(at('33.0198', '-96.6989'))).toBe(false);
  });

  it('is sent with where it came from: the map while its numbers stand, typed once they are changed', () => {
    const picked = {
      ...locationValues(stored),
      ...at('33.050000', '-96.700000'),
      pointFrom: '33.05,-96.7',
      pointSource: 'Geocoder',
      pointQuality: 'Rooftop',
    };
    expect(toLocationRequest(picked, stored)).toMatchObject({
      latitude: 33.05,
      longitude: -96.7,
      coordinateSource: 'Geocoder',
      geocodeQuality: 'Rooftop',
    });
    expect(toLocationRequest({ ...picked, latitude: '33.06' }, stored)).toMatchObject({
      latitude: 33.06,
      coordinateSource: 'Typed',
      geocodeQuality: null,
    });
    // The recorded point typed again is the recorded point.
    expect(toLocationRequest({ ...picked, ...at('33.01980', '-96.6989') }, stored).coordinateSource).toBe('Legacy');
    expect(toLocationRequest({ ...picked, ...at('', '') }, stored)).toMatchObject({
      latitude: null,
      longitude: null,
      coordinateSource: null,
    });
    expect(sourceText('Geocoder', 'Interpolated', 30)).toBe(
      'From an address search, estimated along the street, within 30 meters',
    );
  });
});

describe('what the index is asked for', () => {
  const ask = (values: Partial<ReturnType<typeof locationValues>>) =>
    matchRequest({ ...locationValues(), ...values }, 'x');

  it('is nothing until the place can be told from others', () => {
    expect(ask({ streetNumber: '100' })).toBeUndefined();
    expect(ask({ streetAddress: 'Main' })).toBeUndefined();
    expect(ask({ kind: 'Intersection', streetAddress: '15th', city: 'Plano' })).toBeUndefined();
    expect(ask({ kind: 'NamedPlace', commonPlaceName: 'Haggard Park' })).toBeUndefined();
    expect(ask({ kind: 'DescribedPlace', placeDescription: 'Under the bridge', city: 'Plano' })).toBeUndefined();
    expect(ask({ kind: 'CoordinatesOnly', latitude: '33' })).toBeUndefined();
    expect(ask({ streetAddress: 'Main', city: 'Plano' })).toMatchObject({
      kind: 'Address',
      streetAddress: 'Main',
      city: 'Plano',
      excludeLocationId: 'x',
    });
    expect(ask({ kind: 'CoordinatesOnly', latitude: '33', longitude: '-96' })).toMatchObject({ latitude: 33 });
  });
});
