import {
  locationFormSchema,
  locationLabels,
  locationServerFields,
  locationValues,
  coordinatesHint,
  parseCoordinates,
  toLocationRequest,
  toUpdateLocationRequest,
} from './locationForm';
import type { Location } from './api';
import { serverFieldKey } from '../../components/form';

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
  coordinates: '33.0198, -96.6989',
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
      coordinates: 100,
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

  it('round-trips a stored location: what the user did not touch goes back as loaded', () => {
    const body = toLocationRequest(locationValues(stored), stored, () => false);
    expect(body).toEqual({
      streetNumber: '4521',
      preDirectionId: stored.preDirectionId,
      streetAddress: 'Maple',
      streetTypeId: stored.streetTypeId,
      postDirectionId: null,
      aptSuite: null,
      city: 'Plano',
      stateId: stored.stateId,
      zip: '75074',
      countryId: null,
      commonPlaceName: null,
      coordinates: '33.0198, -96.6989',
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

  it('sends neither the kind nor any field it does not show, so the server keeps them (1.12 PR 2)', () => {
    // A location another client gave a county and a second name: a body with `kind` would replace the whole of it.
    const latest = {
      ...stored,
      kind: 'Address',
      county: 'Collin',
      unitType: 'STE',
      placeNames: ['City Hall', 'The Annex'],
      floors: 3,
    };
    const save = toUpdateLocationRequest(
      { ...locationValues(latest), comments: 'Call first' },
      latest,
      () => true,
      null,
    );
    const create = toLocationRequest({ ...locationValues(), streetAddress: 'Main', city: 'Plano' });
    for (const body of [save, create]) {
      expect(Object.keys(body)).toEqual(expect.arrayContaining(['streetAddress', 'commonPlaceName']));
      for (const field of [
        'kind',
        'crossPreDirectionId',
        'crossStreetName',
        'crossStreetTypeId',
        'crossPostDirectionId',
        'unitType',
        'county',
        'placeDescription',
        'placeNames',
        'premiseTypeCode',
        'floors',
      ]) {
        expect(body).not.toHaveProperty(field);
      }
    }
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
      'Coordinates',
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

describe('coordinates', () => {
  it('reads "latitude, longitude" in range and nothing else', () => {
    expect(parseCoordinates('33.0198, -96.6989')).toEqual({ lat: 33.0198, lng: -96.6989 });
    expect(parseCoordinates('33,-96')).toEqual({ lat: 33, lng: -96 });
    expect(parseCoordinates('+33.0198, -96.')).toEqual({ lat: 33.0198, lng: -96 });
    expect(parseCoordinates('91, 0')).toBeNull();
    expect(parseCoordinates('behind the grain elevator')).toBeNull();
    expect(parseCoordinates('')).toBeNull();
    expect(parseCoordinates(null)).toBeNull();
  });

  it('has a hint for whatever the server would refuse, and none for a point', () => {
    for (const taken of ['', '  ', '33.0198, -96.6989', '13.444, 144.794', '-14.271, -170.132', '0, -96.6989'])
      expect(coordinatesHint(taken), taken).toBeUndefined();
    expect(coordinatesHint('behind the grain elevator')).toMatch(/does not read/);
    expect(coordinatesHint('-96.6989, 33.0198')).toMatch(/does not read/);
    expect(coordinatesHint('-84.388, 33.749')).toMatch(/look swapped/);
    expect(coordinatesHint('0, 0')).toMatch(/no position/);
    expect(coordinatesHint('0.0000001, -0.0')).toMatch(/no position/);
  });
});
