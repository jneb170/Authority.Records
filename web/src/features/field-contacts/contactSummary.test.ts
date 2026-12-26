// The words of the field contact's header (roadmap 4.13 PR 2): what its parts say, what they withhold included.
import type { FieldContact } from './api';
import { contactSummary } from './contactSummary';
import { shownInPart, vehicleNotShown } from './labels';
import { contact, contactOptions } from './testData';

const say = (change: Partial<FieldContact> = {}, options = contactOptions()) =>
  contactSummary(contact(change), options, '24h');
const cell = (label: string, change: Partial<FieldContact> = {}) => say(change).cells.find((c) => c.label === label);
const person = (over: object = {}) =>
  ({ lineId: 'p1', role: 'Contacted', nameWithheld: false, snapshot: { displayName: 'Reyes, Ana' }, ...over }) as never;
const vehicle = (over: object = {}) =>
  ({
    lineId: 'v1',
    snapshot: { modelYear: 2019, make: 'Ford', model: 'F-150' },
    plateNumber: 'ABC1234',
    plateStateCode: 'TX',
    ...over,
  }) as never;
const stop = (answers: object, over: object = {}) =>
  ({
    kind: 'MotorVehicleStop',
    stopData: { answers, offenseCharge: null, textWithheld: false },
    ...over,
  }) as Partial<FieldContact>;

describe('the field contact’s header', () => {
  it('is headed by the kind, and a stop’s result in the state’s words', () => {
    expect(say().headline).toBe('Detention');
    expect(say(stop({ result: 'WARN' })).headline).toBe('Motor vehicle stop: WARN words');
    expect(say(stop({ result: 'OLD' })).headline).toBe('Motor vehicle stop: OLD');
    expect(say(stop({ result: null })).headline).toBe('Motor vehicle stop');
    // Where the state asks for no stop data the page has no such part, so the header has none of it.
    expect(say(stop({ result: 'WARN' }), contactOptions(null)).headline).toBe('Motor vehicle stop');
  });

  it('names the first person as their part does, a withheld one included', () => {
    expect(cell('Who', { persons: [person()] })).toMatchObject({ lines: ['Reyes, Ana'], notes: ['Person contacted'] });
    expect(cell('Who', { persons: [person(), person(), person()] })).toMatchObject({ lines: ['Reyes, Ana + 2 more'] });
    expect(cell('Who', { persons: [person({ nameWithheld: true, snapshot: null })] })).toMatchObject({
      lines: ['Name withheld'],
    });
    expect(cell('Who', { persons: [person({ nameWithheld: true, pseudonym: 'Pat', snapshot: null })] })).toMatchObject({
      lines: ['Pat'],
    });
    expect(cell('Who', { persons: [person({ nameHidden: true, snapshot: null })] })).toMatchObject({
      lines: ['A person whose name record you may not see'],
    });
    expect(cell('Who')).toMatchObject({ lines: ['Nobody was spoken to or identified.'], muted: true });
  });

  it('says the reason, a stop’s in the state’s words, and the first vehicle', () => {
    expect(cell('What')).toMatchObject({ lines: ['Suspicious person'], muted: false, notes: [] });
    expect(cell('What', stop({ reason: 'MOVING' }, { vehicles: [vehicle(), vehicle()] }))).toMatchObject({
      lines: ['MOVING words'],
      notes: ['2019 Ford F-150 · ABC1234 TX + 1 more'],
    });
    expect(cell('What', { reason: null })).toMatchObject({ lines: ['No reason given'], muted: true });
  });

  it('says a vehicle is withheld as its part does, and one known by its description by that', () => {
    const withheld = { snapshot: null, plateNumber: null, vehicleWithheld: true };
    expect(cell('What', { vehicles: [vehicle(withheld)] })).toMatchObject({
      notes: ['A vehicle withheld from you', vehicleNotShown],
    });
    const seen = { snapshot: null, plateNumber: null, description: 'Silver sedan\nloud exhaust' };
    expect(cell('What', { vehicles: [vehicle(seen)] })).toMatchObject({ notes: ['Silver sedan'] });
    expect(cell('What', { vehicles: [vehicle({ ...seen, descriptionWithheld: true })] })).toMatchObject({
      notes: ['Silver sedan', shownInPart],
    });
  });

  it('says when on the contact’s own clock, and how long it lasted', () => {
    expect(cell('When')).toMatchObject({ lines: ['Nov 20, 2026, 14:05 CST'], notes: ['No end time given'] });
    const lasted = (endedAt: string) => cell('When', { endedAt });
    expect(lasted('2026-11-20T14:25:00-06:00')).toMatchObject({ notes: ['Lasted 20 minutes'] });
    expect(lasted('2026-11-20T16:06:00-06:00')).toMatchObject({ notes: ['Lasted 2 hours 1 minute'] });
    expect(lasted('2026-11-20T15:05:00-06:00')).toMatchObject({ notes: ['Lasted 1 hour'] });
    expect(lasted('2026-11-20T14:05:20-06:00')).toMatchObject({ notes: ['Lasted less than a minute'] });
  });

  it('says a hidden place is not shown, never that there is none', () => {
    expect(cell('Where', { locationDetail: 'By the pump' })).toMatchObject({
      lines: ['1 Main St'],
      notes: ['By the pump'],
    });
    expect(cell('Where', { locationHidden: true, place: null, locationDetail: 'By the pump' })).toMatchObject({
      lines: ['Not shown to you'],
      muted: true,
      notes: ['By the pump'],
    });
    expect(cell('Where', { place: null })).toMatchObject({ lines: ['No location chosen'], muted: true });
  });
});

it('the beat stands under the place, and a place not shown gives none away', () => {
  const areas = [
    {
      layerId: 'b',
      layerKind: 'Beat',
      layerName: 'Patrol beats',
      method: 'Coordinates',
      areaCode: '11',
      areaName: '11',
    },
  ] as FieldContact['areas'];
  const where = (change: Partial<FieldContact>) => JSON.stringify(cell('Where', { areas, ...change }));
  expect(where({})).toContain('Beat 11');
  expect(where({ locationHidden: true })).not.toContain('Beat');
  expect(where({ place: null })).not.toContain('Beat');
});
