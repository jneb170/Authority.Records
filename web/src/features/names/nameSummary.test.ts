// The words of a name's header (roadmap 4.13 PR 3): each cell for what the server gave, and for what it did not.
import type { Location } from '../../api/lookups';
import type { LastReport, ReportsRead } from '../../components/reportWords';
import type { Read, Source } from '../../components/sourceState';
import type { Name } from './api';
import { nameSummary, type NameWords } from './nameSummary';

const read = <T>(data: T): Read<T> => ({ status: 'read', data });
const address = { streetLine: '100 Main St', city: 'Plano', zip: '75074' };
const home = read(address as Location);
const labels: Record<string, string> = { m: 'Male', w: 'White', br: 'Brown', bl: 'Blue' };

const person = (over: object = {}) =>
  ({
    nameType: 'Person',
    lastOrBusinessName: 'Carter',
    firstName: 'Marcus',
    recordNumber: 10000,
    dateOfBirth: '1994-03-12T00:00:00',
    sexId: 'm',
    raceId: 'w',
    heightInches: 71,
    weightLbs: 180,
    hairColorId: 'br',
    eyeColorId: 'bl',
    createdAtUtc: '2026-01-01T12:00:00',
    updatedAtUtc: '2026-01-02T12:00:00',
    socialSecurityNumber: '***-**-6789',
    fbiNumber: 'FBI-55555',
    localNumber: 'LOC-44444',
    driversLicenseNumber: 'TX-33333',
    ...over,
  }) as unknown as Name;
const organization = (over: object = {}) =>
  person({ nameType: 'Business', lastOrBusinessName: 'Quick Stop, LLC', firstName: null, dateOfBirth: null, ...over });

const report: LastReport = {
  reportType: 'Incident',
  reportId: 'i1',
  recordNumber: 100,
  reportNumber: '26-004583',
  date: '2026-11-20',
  isVoided: false,
};
const onReports = (lastReport: LastReport | null, withheldReportTypes: string[] = []): Read<ReportsRead> =>
  read({ lastReport, withheldReportTypes });

const say = (name = person(), over: Partial<NameWords> = {}) =>
  nameSummary(name, {
    title: 'Carter, Marcus',
    label: (_type, id) => (id ? labels[id] : undefined),
    organizationType: undefined,
    today: '2026-12-24',
    when: (utc) => `at ${utc.slice(0, 10)}`,
    photo: undefined,
    reports: onReports(null),
    canReadProperty: true,
    canReadVehicles: true,
    switchedOffModules: ['citations'],
    address: home,
    ...over,
  });
const cell = (label: string, name = person(), over: Partial<NameWords> = {}) =>
  say(name, over).cells.find((c) => c.label === label);

describe('a name’s header', () => {
  it('is headed by the name as the page has it', () => {
    expect(say(person(), { title: 'Carter Jr, Marcus' }).headline).toBe('Carter Jr, Marcus');
  });

  it('says when a person was born, their age today, sex and race', () => {
    expect(cell('Who')).toMatchObject({
      lines: ['Born 03/12/1994'],
      muted: false,
      notes: ['Age 32, Male, White'],
      image: undefined,
    });
    expect(cell('Who', person({ dateOfBirth: null, sexId: null, raceId: null }))).toMatchObject({
      lines: ['Date of birth not recorded'],
      muted: true,
      notes: ['Sex not recorded, Race not recorded'],
    });
  });

  it('counts a deceased person’s age to the day they died', () => {
    expect(cell('Who', person({ deceasedDate: '2020-03-11T00:00:00' }))).toMatchObject({
      lines: ['Born 03/12/1994', 'Deceased 03/11/2020'],
      muted: false,
      notes: ['Age 25 at death, Male, White'],
    });
    expect(cell('Who', person({ dateOfBirth: null, deceasedDate: '2020-03-11T00:00:00' }))).toMatchObject({
      lines: ['Date of birth not recorded', 'Deceased 03/11/2020'],
      muted: false,
    });
  });

  it('shows the photo it is given, and only that one', () => {
    expect(cell('Who', person({ primaryMugshotUrl: '/mugshots/1' }))).toMatchObject({ image: undefined });
    expect(cell('Who', person(), { photo: { src: '/mugshots/1', isPrimary: true } })).toMatchObject({
      image: { src: '/mugshots/1', alt: 'Primary photo of Carter, Marcus' },
    });
    // The server left out the primary one without saying so: another is not called that.
    expect(cell('Who', person(), { photo: { src: '/mugshots/2', isPrimary: false } })).toMatchObject({
      image: { src: '/mugshots/2', alt: 'Photo of Carter, Marcus' },
    });
  });

  it('describes a person by what is recorded', () => {
    expect(cell('What')).toMatchObject({ lines: ['5′ 11″, 180 lb'], notes: ['Hair: Brown, Eyes: Blue'] });
    expect(cell('What', person({ heightInches: null, weightLbs: null, eyeColorId: null }))).toMatchObject({
      lines: ['Hair: Brown'],
      notes: [],
    });
    const nothing = { heightInches: null, weightLbs: null, hairColorId: null, eyeColorId: null };
    expect(cell('What', person(nothing))).toEqual({
      label: 'What',
      lines: ['Height, weight, hair and eyes not recorded'],
      muted: true,
    });
  });

  it('says an organization’s type, when it closed, and its first phone', () => {
    expect(cell('Who', organization(), { organizationType: 'Store' })).toMatchObject({ lines: ['Store'], notes: [] });
    expect(cell('Who', organization({ closedOn: '2026-05-01' }))).toMatchObject({
      lines: ['Type not recorded'],
      muted: true,
      notes: ['Closed on 05/01/2026'],
    });
    expect(cell('What', organization({ workPhone: '972-555-0100', workPhoneExtension: '4' }))).toMatchObject({
      lines: ['972-555-0100 ext. 4'],
    });
    expect(cell('What', organization())).toMatchObject({ lines: ['No phone number recorded'], muted: true });
  });

  it('says when they were last on a report the user can open, and when the name was first recorded', () => {
    expect(cell('When', person(), { reports: onReports(report) })).toEqual({
      label: 'When',
      lines: ['Nov 20, 2026'],
      notes: ['Last on a report you can open: Incident 26-004583', 'First recorded in the index at 2026-01-01'],
    });
    expect(cell('When', person(), { reports: onReports({ ...report, isVoided: true }) })).toMatchObject({
      notes: [
        'Last on a report you can open: Incident 26-004583 (voided)',
        'First recorded in the index at 2026-01-01',
      ],
    });
    // A type the role cannot read is not a hint that the date is not the last: the line says "you can open" already.
    expect(cell('When', person(), { reports: onReports({ ...report, reportNumber: null }, ['Arrest']) })).toMatchObject(
      { notes: ['Last on a report you can open: Incident 100', 'First recorded in the index at 2026-01-01'] },
    );
  });

  it('says when the name was first recorded, and last changed if it was, without a report to name', () => {
    expect(cell('When')).toMatchObject({
      lines: ['at 2026-01-01'],
      notes: ['First recorded in the index', 'Last changed at 2026-01-02', 'No report listed'],
    });
    expect(cell('When', person({ updatedAtUtc: '2026-01-01T12:00:00' }))).toMatchObject({
      notes: ['First recorded in the index', 'No report listed'],
    });
  });

  it('says why it names no report where it was not told, and nothing that hints at a hidden one', () => {
    const notes = (reports: Source<ReportsRead>) => {
      const when = cell('When', person({ updatedAtUtc: '2026-01-01T12:00:00' }), { reports });
      return when && 'notes' in when ? when.notes?.slice(1) : undefined;
    };
    expect(notes({ status: 'notAllowed' })).toEqual(['Your role cannot read reports']);
    expect(notes({ status: 'failed' })).toEqual(['Your agency’s reports could not be read']);
    expect(notes({ status: 'notRead' })).toEqual([]);
    expect(cell('When', person(), { reports: { status: 'loading' } })).toEqual({ label: 'When', loading: true });
    const arrests = 'Arrests are withheld: your roles cannot read them.';
    expect(notes(onReports(null, ['Arrest']))).toEqual(['No report listed', arrests]);
    // Nothing was looked at: not "no report listed".
    expect(notes(onReports(null, ['Incident', 'Arrest', 'Citation']))).toEqual([
      'Incidents and arrests are withheld: your roles cannot read them. Citations are switched off for this agency.',
    ]);
  });

  it('says that the role cannot read a part of a report that can name them, only where there is no report to name', () => {
    const reader = (canReadProperty: boolean, canReadVehicles: boolean, reports = onReports(null)) => {
      const when = cell('When', person({ updatedAtUtc: '2026-01-01T12:00:00' }), {
        canReadProperty,
        canReadVehicles,
        reports,
      });
      return when && 'notes' in when ? when.notes?.slice(1) : undefined;
    };
    expect(reader(false, true)).toEqual(['No report listed', 'Your role cannot read property on reports']);
    expect(reader(false, false)).toEqual(['No report listed', 'Your role cannot read property or vehicles on reports']);
    expect(reader(false, false, onReports(report))).toEqual(['First recorded in the index at 2026-01-01']);
    expect(reader(false, false, onReports(null, ['Incident', 'Arrest', 'Citation']))).toHaveLength(1);
  });

  it('says where, or why it cannot', () => {
    expect(cell('Where')).toMatchObject({ lines: ['100 Main St'], notes: ['Plano 75074', 'Primary address'] });
    expect(cell('Where', person(), { address: undefined })).toMatchObject({
      lines: ['No primary address'],
      muted: true,
    });
    // Only the Addresses card's words. "[Withheld]" in an address's description, beside this name, would say who it stands for.
    const at = (over: object) =>
      cell('Where', person(), {
        address: { status: 'read', data: { ...address, placeDescription: '[Withheld]’s unit', ...over } as Location },
      });
    expect(at({ commonPlaceName: 'The shelter' })).toMatchObject({
      lines: ['100 Main St'],
      notes: ['Plano 75074', 'Primary address'],
    });
    expect(at({ streetLine: null, streetAddress: null, address: null })).toMatchObject({
      lines: ['No street address listed'],
      muted: true,
      notes: ['Plano 75074', 'Primary address'],
    });
    // A place that is not a street address: the server's line is its description, and it is said once, as in the card.
    expect(
      at({ kind: 'DescribedPlace', streetLine: 'Behind the barn', placeDescription: 'Behind the barn' }),
    ).toMatchObject({
      lines: ['Behind the barn'],
      notes: ['Plano 75074', 'Primary address'],
    });
    const state = (status: string) => cell('Where', person(), { address: { status } as Source<Location> });
    expect(state('notAllowed')).toMatchObject({ lines: ['Your role cannot read locations'], muted: true });
    expect(state('loading')).toEqual({ label: 'Where', loading: true });
    expect(state('failed')).toMatchObject({ lines: ['Could not be read'], muted: true });
    expect(state('notRead')).toBeUndefined();
  });

  it('holds no identifier, and nothing of warrants or protection orders', () => {
    const all = JSON.stringify([say(), say(organization())]);
    for (const secret of ['6789', '55555', '44444', '33333']) expect(all).not.toContain(secret);
    expect(all).not.toMatch(/warrant|protect/i);
  });

  it('says of a merged name what its record still holds', () => {
    expect(say(person({ mergedIntoNameId: 'n2', isRetired: true }))).toEqual(say());
  });
});
