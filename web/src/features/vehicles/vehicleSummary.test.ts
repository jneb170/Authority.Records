// The words of a vehicle's header (roadmap 4.13 PR 3): each cell for what the server gave, and for what it did not.
import type { ReportsRead } from '../../components/reportWords';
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

const onReports = (lastReport: object | null, withheldReportTypes: string[] = []) =>
  ({ status: 'read', data: { lastReport, withheldReportTypes } }) as Source<ReportsRead>;
const stop = {
  reportType: 'Citation',
  reportId: 'c1',
  recordNumber: 300,
  reportNumber: 'CT-300',
  date: '2026-12-02',
  isVoided: false,
};

const say = (
  of = vehicle(),
  status: VehicleWords['status'] = entries(),
  reports = onReports(null),
  canReadProperty = true,
) =>
  vehicleSummary(of, {
    status,
    reports,
    canReadProperty,
    switchedOffModules: ['citations'],
    when: (utc) => `at ${utc.slice(0, 10)}`,
  });
const cell = (label: string, of = vehicle(), status?: VehicleWords['status'], reports?: Source<ReportsRead>) =>
  say(of, status, reports).cells.find((c) => c.label === label);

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
      notes: ['Newest status listed for your agency', 'No report listed'],
    });
    expect(cell('When', vehicle(), entries({ ...stolen, statusLabel: null }))).toMatchObject({
      lines: ['Status not in your list, Nov 20, 2026'],
    });
    expect(cell('When')).toMatchObject({
      lines: ['at 2026-01-01'],
      notes: ['Entered in the index', 'No report listed'],
    });
    expect(cell('When', vehicle({ createdAtUtc: null }))).toMatchObject({ lines: ['Entered by your agency'] });
    expect(cell('When', vehicle({ enteredByYourAgency: false, createdAtUtc: null }))).toMatchObject({
      lines: ['Entered by another agency in your jurisdiction'],
      muted: true,
    });
  });

  it('says when the vehicle was last on a report the user can open, after the newest status when there is one', () => {
    expect(cell('When', vehicle(), entries(stolen), onReports(stop, ['Arrest']))).toMatchObject({
      lines: ['Stolen, Nov 20, 2026'],
      notes: ['Newest status listed for your agency', 'Last on a report you can open: Citation CT-300, Dec 2, 2026'],
    });
    expect(cell('When', vehicle(), entries(), onReports(stop))).toEqual({
      label: 'When',
      lines: ['Dec 2, 2026'],
      notes: ['Last on a report you can open: Citation CT-300'],
    });
  });

  it('says why it names no report where it was not told, in the reports part’s words', () => {
    const notes = (reports: Source<ReportsRead>) => {
      const when = cell('When', vehicle(), entries(stolen), reports);
      return when && 'notes' in when ? when.notes?.slice(1) : undefined;
    };
    expect(notes({ status: 'failed' })).toEqual(['Your agency’s reports could not be read']);
    expect(notes(onReports(null, ['Citation']))).toEqual([
      'No report listed',
      'Citations are switched off for this agency.',
    ]);
    expect(cell('When', vehicle(), entries(stolen), { status: 'loading' })).toEqual({ label: 'When', loading: true });
    // A stolen vehicle is on its report as property, which this role does not read.
    const withoutProperty = say(vehicle(), entries(), onReports(null), false).cells.find((c) => c.label === 'When');
    expect(withoutProperty).toMatchObject({
      notes: ['Entered in the index', 'No report listed', 'Your role cannot read property on reports'],
    });
  });

  it('says that a status is loading or could not be read', () => {
    const state = (status: string) => cell('When', vehicle(), { status } as Source<never>);
    expect(state('loading')).toEqual({ label: 'When', loading: true });
    expect(state('failed')).toMatchObject({
      notes: ['Entered in the index', 'No report listed', 'Your agency’s status could not be read'],
    });
    const failed = { status: 'failed' } as Source<never>;
    expect(cell('When', vehicle(), failed, onReports(stop))).toMatchObject({
      lines: ['Dec 2, 2026'],
      notes: ['Last on a report you can open: Citation CT-300', 'Your agency’s status could not be read'],
    });
  });

  it('never says that a vehicle is not stolen or has no status, and leaves another agency’s notice to its warning', () => {
    const statusNotices = [{ statusLabel: 'Stolen', agencyName: 'Arlington PD' }];
    const all = JSON.stringify([say(), say(vehicle({ statusNotices }))]);
    expect(all).not.toMatch(/stolen|no status|Arlington/i);
  });
});
