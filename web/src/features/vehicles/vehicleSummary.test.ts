// The words of a vehicle's header (roadmap 4.13 PR 3): each cell for what the server gave, and for what it did not.
import type { Source } from '../../components/sourceState';
import type { Vehicle } from './api';
import { vehicleSummary, type VehicleWords } from './vehicleSummary';

const link = (over: object = {}) => ({
  role: 'RegisteredOwner',
  roleLabel: 'Registered owner',
  lastOrBusinessName: 'Doe',
  firstName: 'John',
  nameRecordNumber: 7,
  mergedIntoNameRecordNumber: null,
  isCurrent: true,
  isRemoved: false,
  fromDate: null,
  ...over,
});
const plate = (over: object = {}) => ({
  number: 'ABC1234',
  stateCode: 'TX',
  stateLabel: 'Texas',
  isCurrent: true,
  isRemoved: false,
  fromDate: null,
  ...over,
});
const vehicle = (over: object = {}) =>
  ({
    modelYear: 2003,
    makeLabel: 'Honda',
    model: 'Accord',
    primaryColorLabel: 'Blue',
    vehicleTypeCode: 'Automobile',
    vehicleTypeLabel: null,
    vinState: 'Known',
    vin: '1HGCM82633A004352',
    plates: [plate()],
    personLinks: [link()],
    statusNotices: [],
    enteredByYourAgency: true,
    createdAtUtc: '2026-01-01T12:00:00',
    ...over,
  }) as unknown as Vehicle;
const entries = (...list: object[]) =>
  ({ status: 'read', data: { entries: list } }) as unknown as VehicleWords['status'];
const stolen = { statusLabel: 'Stolen', effectiveDate: '2026-11-20T00:00:00', isRemoved: false };

const say = (of = vehicle(), status: VehicleWords['status'] = entries()) =>
  vehicleSummary(of, { status, when: (utc) => `at ${utc.slice(0, 10)}` });
const cell = (label: string, of = vehicle(), status?: VehicleWords['status']) =>
  say(of, status).cells.find((c) => c.label === label);

describe('a vehicle’s header', () => {
  it('is headed by the vehicle, with who, what and when', () => {
    expect(say().headline).toBe('2003 Honda Accord');
    // NCIC's cross-reference in a make's label is not part of the vehicle's name.
    expect(
      say(vehicle({ makeLabel: 'FORD (ALSO SEE ENGLISH FRENCH GERMAN AND ITALIAN FORD)', model: 'F-150' })).headline,
    ).toBe('2003 FORD F-150');
    expect(say().cells.map((c) => c.label)).toEqual(['Who', 'What', 'When']);
  });

  it('names the current registered owner, in the words of the people part', () => {
    expect(cell('Who')).toMatchObject({ lines: ['Doe, John'], muted: false, notes: ['Registered owner'] });
    const two = [link({ fromDate: '2020-01-01' }), link({ lastOrBusinessName: 'Roe', fromDate: '2024-01-01' })];
    expect(cell('Who', vehicle({ personLinks: two }))).toMatchObject({ lines: ['Roe, John + 1 more'] });
    expect(cell('Who', vehicle({ personLinks: [link({ lastOrBusinessName: null })] }))).toMatchObject({
      lines: ['Name not readable'],
      muted: true,
    });
  });

  it('never takes a withheld list for an empty one, nor an ended or removed link for the owner', () => {
    expect(cell('Who', vehicle({ personLinks: null }))).toMatchObject({ lines: ['Your role cannot read names'] });
    for (const links of [
      [],
      [link({ isCurrent: false })],
      [link({ isRemoved: true })],
      [link({ role: 'Lienholder', roleLabel: 'Lienholder' })],
    ])
      expect(cell('Who', vehicle({ personLinks: links }))).toMatchObject({ lines: ['No owner listed'], muted: true });
  });

  it('counts an owner once when a merge left a link on the old record', () => {
    const old = link({ lastOrBusinessName: 'Do', nameRecordNumber: 3, mergedIntoNameRecordNumber: 7 });
    expect(cell('Who', vehicle({ personLinks: [old, link()] }))).toMatchObject({ lines: ['Doe, John'] });
    expect(cell('Who', vehicle({ personLinks: [old] }))).toMatchObject({ lines: ['Do, John'] });
  });

  it('says the current plate, the look and the VIN', () => {
    expect(cell('What')).toMatchObject({
      lines: ['ABC1234 (Texas)'],
      notes: ['Blue, Automobile', 'VIN 1HGCM82633A004352'],
    });
    const plates = [plate(), plate({ number: 'XYZ9', fromDate: '2024-01-01' }), plate({ isCurrent: false })];
    expect(cell('What', vehicle({ plates }))).toMatchObject({ lines: ['XYZ9 (Texas) + 1 more'] });
    const bare = { plates: [plate({ isRemoved: true })], vinState: 'Unknown', vin: null };
    expect(cell('What', vehicle({ ...bare, primaryColorLabel: null, vehicleTypeCode: null }))).toMatchObject({
      lines: ['No plate listed'],
      muted: true,
      notes: ['VIN unknown'],
    });
  });

  it('says the newest status listed that stands, else when the vehicle was entered', () => {
    expect(cell('When', vehicle(), entries({ ...stolen, isRemoved: true }, stolen))).toMatchObject({
      lines: ['Stolen, Nov 20, 2026'],
      notes: ['Newest status listed for your agency'],
    });
    expect(cell('When', vehicle(), entries({ ...stolen, statusLabel: null }))).toMatchObject({
      lines: ['Status not in your list, Nov 20, 2026'],
    });
    expect(cell('When')).toMatchObject({ lines: ['at 2026-01-01'], notes: ['Entered in the index'] });
    expect(cell('When', vehicle({ createdAtUtc: null }))).toMatchObject({ lines: ['Entered by your agency'] });
    expect(cell('When', vehicle({ enteredByYourAgency: false, createdAtUtc: null }))).toMatchObject({
      lines: ['Entered by another agency in your jurisdiction'],
      muted: true,
    });
  });

  it('says that a status is loading or could not be read', () => {
    const state = (status: string) => cell('When', vehicle(), { status } as Source<never>);
    expect(state('loading')).toEqual({ label: 'When', loading: true });
    expect(state('failed')).toMatchObject({
      notes: ['Entered in the index', 'Your agency’s status could not be read'],
    });
  });

  it('never says that a vehicle is not stolen or has no status, and leaves another agency’s notice to its warning', () => {
    const statusNotices = [{ statusLabel: 'Stolen', agencyName: 'Arlington PD' }];
    const all = JSON.stringify([say(), say(vehicle({ statusNotices }))]);
    expect(all).not.toMatch(/stolen|no status|Arlington/i);
  });
});
