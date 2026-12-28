// The words of a property item's header (roadmap 4.13 PR 3): each cell for what the server gave, and for what it did not.
import type { Source } from '../../components/sourceState';
import type { PropertyItem } from './api';
import { propertySummary, type PropertyWords } from './propertySummary';

const item = (over: object = {}) =>
  ({
    propertyDescriptionLabel: 'Computer hardware/software',
    make: 'Dell',
    model: 'Latitude 5440',
    serialNumberState: 'Known',
    serialNumber: '5CG-1234',
    ownerAppliedNumber: null,
    color: 'Black',
    caliber: null,
    reportedStolenBy: [],
    enteredByYourAgency: true,
    createdAtUtc: '2026-01-01T12:00:00',
    ...over,
  }) as unknown as PropertyItem;
type Entry = Record<'ownerType' | 'ownerId' | 'ownerNumber', string>;
/** The server's answer: the newest report is the first entry's unless a test says which. */
const onReports = (involvements: Entry[] | null, withheldReportTypes: string[] = [], newest = involvements?.[0]) =>
  ({
    status: 'read',
    data: {
      involvements,
      withheldReportTypes,
      lastReport: newest && {
        reportType: newest.ownerType,
        reportId: newest.ownerId,
        recordNumber: 100,
        reportNumber: newest.ownerNumber,
        date: '2026-11-19',
        isVoided: false,
      },
    },
  }) as unknown as PropertyWords['reports'];
const theft = {
  ownerType: 'Incident',
  ownerId: 'i1',
  linkedAtUtc: '2026-11-21T12:00:00',
  ownerNumber: '26-004583',
  roleLabel: 'Stolen',
  involvedOn: '2026-11-20T00:00:00',
};

const say = (of = item(), reports: PropertyWords['reports'] = onReports([])) =>
  propertySummary(of, {
    reports,
    when: (utc) => `at ${utc.slice(0, 10)}`,
    switchedOffModules: ['citations'],
  });
const cell = (label: string, of = item(), reports?: PropertyWords['reports']) =>
  say(of, reports).cells.find((c) => c.label === label);

describe('a property item’s header', () => {
  it('is headed by the item, and says who only of the agencies that report it stolen', () => {
    expect(say().headline).toBe('Dell Latitude 5440 (Computer hardware/software)');
    expect(say().cells.map((c) => c.label)).toEqual(['What', 'When']);
    expect(cell('Who', item({ reportedStolenBy: ['Arlington PD'] }))).toMatchObject({
      lines: ['Arlington PD'],
      notes: ['Reports it stolen'],
    });
    expect(cell('Who', item({ reportedStolenBy: ['Arlington PD', 'Plano PD'] }))).toMatchObject({
      lines: ['Arlington PD', 'Plano PD'],
      notes: ['Report it stolen'],
    });
    expect(cell('Who', item({ reportedStolenBy: null }))).toBeUndefined();
  });

  it('says its numbers and its look', () => {
    expect(cell('What')).toMatchObject({ lines: ['Serial 5CG-1234'], muted: false, notes: ['Black'] });
    expect(cell('What', item({ serialNumberState: 'None', serialNumber: null, color: null }))).toMatchObject({
      lines: ['No serial number'],
      muted: true,
      notes: [],
    });
    expect(cell('What', item({ serialNumberState: 'Unknown', serialNumber: null }))).toMatchObject({
      lines: ['Serial number unknown'],
    });
    expect(cell('What', item({ ownerAppliedNumber: 'PD-77', caliber: '9' }))).toMatchObject({
      notes: ['Owner-applied number PD-77', 'Black, Caliber 9'],
    });
  });

  it('says the newest report the user can open, and the item’s roles on it alone', () => {
    const other = { ...theft, ownerId: 'i2', roleLabel: 'Found' };
    expect(cell('When', item(), onReports([theft, other]))).toMatchObject({
      lines: ['Stolen, Nov 20, 2026'],
      notes: ['Last on a report you can open: Incident 26-004583, Nov 19, 2026'],
    });
    // Which report is the newest is the server's to say, by the reports' own dates, not the order of the entries.
    expect(cell('When', item(), onReports([other, theft], [], theft))).toMatchObject({
      lines: ['Stolen, Nov 20, 2026'],
    });
    expect(cell('When', item(), onReports([{ ...theft, roleLabel: null, involvedOn: null }] as never))).toMatchObject({
      lines: ['Role not in your list'],
      notes: ['Last on a report you can open: Incident 26-004583, Nov 19, 2026'],
    });
  });

  it('says that an item was recovered, though its undated theft was added later the same day', () => {
    const undated = { ...theft, involvedOn: null } as unknown as typeof theft;
    const recovered = { ...theft, roleLabel: 'Recovered' };
    expect(cell('When', item(), onReports([undated, recovered]))).toMatchObject({
      lines: ['Recovered, Nov 20, 2026', 'Stolen'],
      notes: ['Last on a report you can open: Incident 26-004583, Nov 19, 2026'],
    });
  });

  it('says when the item was entered without a report to name, and never that it is on none', () => {
    expect(cell('When')).toEqual({
      label: 'When',
      lines: ['at 2026-01-01'],
      notes: ['Entered in the index', 'No report listed'],
    });
    expect(cell('When', item({ enteredByYourAgency: false, createdAtUtc: null }))).toMatchObject({
      lines: ['Entered by another agency in your jurisdiction'],
      muted: true,
    });
    expect(cell('When', item({ createdAtUtc: null }))).toMatchObject({ lines: ['Entered by your agency'] });
  });

  it('says which reports are withheld when it has none to name, as the reports part does', () => {
    const notes = (reports: PropertyWords['reports']) => {
      const when = cell('When', item(), reports);
      return when && 'notes' in when ? when.notes : undefined;
    };
    const arrests = 'Arrests are withheld: your roles cannot read them.';
    expect(notes(onReports([], ['Arrest']))).toEqual(['Entered in the index', 'No report listed', arrests]);
    expect(notes(onReports(null, ['Incident', 'Arrest', 'Citation']))).toEqual([
      'Entered in the index',
      'Incidents and arrests are withheld: your roles cannot read them. Citations are switched off for this agency.',
    ]);
    expect(notes({ status: 'notAllowed' })).toEqual(['Entered in the index', 'Your role cannot read reports']);
    // The newest one it can name is said to be only that.
    expect(notes(onReports([theft], ['Arrest']))).toEqual([
      'Last on a report you can open: Incident 26-004583, Nov 19, 2026',
    ]);
  });

  it('says that the reports are loading or could not be read', () => {
    const state = (status: string) => cell('When', item(), { status } as Source<never>);
    expect(state('loading')).toEqual({ label: 'When', loading: true });
    expect(state('failed')).toMatchObject({
      notes: ['Entered in the index', 'Your agency’s reports could not be read'],
    });
  });
});
