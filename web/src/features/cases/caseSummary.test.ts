// The words of the case's header (roadmap 4.13 PR 2): the report's part of it only for a reader who may open the report,
// and nothing claimed of a list that may leave somebody out.
import type { Read, Source } from '../../components/sourceState';
import type { CaseDetail } from './api';
import { caseSummary, type CaseSources } from './caseSummary';
import { caseDetail } from './fixtures';

const read = <T>(data: T): Read<T> => ({ status: 'read', data });
const loading: Source<never> = { status: 'loading' };
const failed: Source<never> = { status: 'failed' };
const notAllowed: Source<never> = { status: 'notAllowed' };
const notRead: Source<never> = { status: 'notRead' };

const victim = (displayName: string, over: object = {}) => ({
  involvementId: displayName,
  nameId: `name-${displayName}`,
  roleValue: 'Victim',
  nameWithheld: false,
  pseudonym: null,
  snapshot: { displayName, nameType: 'Individual', isUnidentified: false },
  ...over,
});
const people = (...list: object[]) => read({ people: list, arrestees: [] } as never);
const arrested = (displayName: string, over: object = {}) => ({
  recordType: 'Arrest',
  nameId: `name-${displayName}`,
  displayName,
  nameWithheld: false,
  pseudonym: null,
  ...over,
});
const withArrests = (...arrestees: object[]) =>
  read({ people: [victim('Patel, Priya')], arrestees } as never) as CaseSources['persons'];
const everything = (over: Partial<CaseSources> = {}): CaseSources => ({
  report: read({ isDeleted: false }),
  persons: people(victim('Patel, Priya')),
  nibrs: read({ victims: [], offenders: [], arrestees: [] } as never),
  location: read({ streetLine: '100 Main St', city: 'Plano', zip: '75074' } as never),
  ...over,
});
const say = (over: Partial<CaseSources> = {}, detail: CaseDetail = caseDetail()) =>
  caseSummary(detail, everything(over), { zone: 'America/Chicago', clock: '24h' });
const cell = (label: string, ...args: Parameters<typeof say>) => say(...args).cells.find((c) => c.label === label);
const hidden = { report: { status: 'hidden' }, persons: notRead, nibrs: notRead, location: undefined } as const;

describe('the case’s header', () => {
  it('is headed by the offense, else the first line of the report’s summary', () => {
    const headline = (summary: object) => say({}, caseDetail({}, summary)).headline;
    expect(headline({ topOffense: 'BURGLARY OF BUILDING' })).toBe('BURGLARY OF BUILDING');
    expect(headline({ incidentSummary: '\nGarage broken into\r\nTwo bikes gone' })).toBe('Garage broken into');
    expect(headline({ incidentSummary: '' })).toBe('No offense listed yet');
    const long = headline({ incidentSummary: 'word '.repeat(60) });
    expect(long.length).toBeLessThanOrEqual(101);
    expect(long.endsWith('word…')).toBe(true);
  });

  it('names the report’s victims and who was arrested', () => {
    // Somebody arrested twice on one report is one person, and a linked citation's defendant was not arrested.
    const persons = withArrests(
      arrested('Doyle, Kevin'),
      arrested('Doyle, Kevin'),
      arrested('Roe, Rick'),
      arrested('Cole, Ann', { recordType: 'Citation' }),
    );
    expect(cell('Who', { persons })).toMatchObject({
      lines: ['Patel, Priya'],
      notes: ['Victim', 'Arrested: Doyle, Kevin + 1 more'],
    });
    const four = people(...['A', 'B', 'C', 'D'].map((n) => victim(n)));
    expect(cell('Who', { persons: four })).toMatchObject({ lines: ['A', 'B', '+ 2 more'], notes: ['Victims'] });
  });

  it('keeps a withheld victim withheld', () => {
    const withheld = victim('x', { nameWithheld: true, snapshot: null });
    expect(cell('Who', { persons: people(withheld) })).toMatchObject({ lines: ['Name withheld'] });
    const shown = victim('Patel, Priya', { pseudonym: 'Pat' });
    expect(cell('Who', { persons: people(shown) })).toMatchObject({ notes: ['Victim', 'Pseudonym on file'] });
  });

  it('names an arrested victim by the pseudonym, as the page’s list of arrests does', () => {
    const dual = arrested('A.B. (pseudonym)', { nameId: null, nameWithheld: true, pseudonym: 'A.B.' });
    expect(cell('Who', { persons: withArrests(dual) })).toMatchObject({
      notes: ['Victim', 'Arrested: A.B. (pseudonym)'],
    });
    expect(cell('Who', { persons: withArrests(arrested('Roe, Rick'), dual) })).toMatchObject({
      notes: ['Victim', 'Arrested: Roe, Rick + 1 more'],
    });
    // One who may see the name is told there is a pseudonym to use.
    const shown = arrested('Doyle, Kevin', { pseudonym: 'A.B.' });
    expect(cell('Who', { persons: withArrests(shown) })).toMatchObject({
      notes: ['Victim', 'Pseudonym on file', 'Arrested: Doyle, Kevin'],
    });
  });

  it('says nothing of arrests when nobody is listed, since one may have been left out', () => {
    expect(cell('Who')).toMatchObject({ notes: ['Victim'] });
  });

  it('says a hidden report is not shown, and names nobody on it, even with answers from before', () => {
    const persons = withArrests(arrested('Doyle, Kevin'));
    expect(cell('Who', { ...hidden, persons })).toEqual({
      label: 'Who',
      lines: ['The report is not shown to you'],
      muted: true,
    });
    expect(cell('Where', hidden)).toMatchObject({ lines: ['The report is not shown to you'], muted: true });
  });

  it('says otherwise for a role that reads no incidents, and nothing of victims without records.read', () => {
    const role = { report: notAllowed, persons: notRead, nibrs: notRead, location: undefined };
    expect(cell('Who', role)).toMatchObject({ lines: ['Your role cannot read incidents'] });
    expect(cell('Where', role)).toMatchObject({ lines: ['Your role cannot read incidents'] });
    expect(cell('Who', { persons: notAllowed, nibrs: notAllowed })).toBeUndefined();
  });

  it('says nothing of a deleted report’s people or place, even with answers from before', () => {
    const deleted = { report: read({ isDeleted: true }) };
    expect(cell('Who', deleted)).toBeUndefined();
    expect(cell('Where', deleted)).toBeUndefined();
  });

  it('claims no victim only once both parts were read', () => {
    expect(cell('Who', { persons: people() })).toMatchObject({ lines: ['No victim listed'], muted: true });
    expect(cell('Who', { persons: people(), nibrs: failed })).toMatchObject({
      lines: ['Not known'],
      notes: ['Victims in the NIBRS part could not be read'],
    });
    const busy = { label: 'Who', loading: true };
    expect(cell('Who', { nibrs: loading })).toEqual(busy);
    expect(cell('Who', { persons: loading })).toEqual(busy);
    expect(cell('Who', { report: loading, persons: notRead, nibrs: notRead })).toEqual(busy);
    expect(cell('Who', { persons: failed })).toMatchObject({ lines: ['Could not be read'] });
    expect(cell('Who', { report: failed, persons: notRead, nibrs: notRead })).toMatchObject({
      lines: ['Could not be read'],
    });
  });

  it('says who has the case and what is due next, overdue in words', () => {
    const task = (typeLabel: string, dueOn: string, over: object = {}) =>
      ({ id: typeLabel, typeLabel, dueOn, isOpen: true, isOverdue: false, ...over }) as never;
    const what = (tasks: CaseDetail['tasks'], summary = {}) => cell('What', {}, caseDetail({ tasks }, summary));
    expect(what([])).toMatchObject({ lines: ['Unassigned'], notes: ['No open task'] });
    const next = [
      task('Canvass', '2026-12-05'),
      task('Pawn check', '2026-11-30'),
      task('Done', '2026-11-01', { isOpen: false }),
    ];
    expect(what(next, { primaryInvestigatorName: 'Dana Whitfield' })).toMatchObject({
      lines: ['Dana Whitfield'],
      notes: ['Primary investigator', 'Next: Pawn check, due Nov 30, 2026'],
    });
    expect(what([task('Canvass', '2026-11-20', { isOverdue: true })])).toMatchObject({
      notes: [{ flag: 'Overdue', text: 'Canvass, due Nov 20, 2026', tone: 'past' }],
    });
  });

  it('says when it opened and was assigned, in the agency’s zone, and where the report puts it', () => {
    expect(cell('When')).toMatchObject({ lines: ['Nov 20, 2026, 10:00 CST'], notes: ['Case opened'] });
    expect(cell('When', {}, caseDetail({}, { assignedAtUtc: '2026-11-22T03:00:00' }))).toMatchObject({
      notes: ['Case opened', 'Assigned Nov 21, 2026'],
    });
    const occurred = (over: object) => cell('When', { report: read({ isDeleted: false, ...over }) });
    expect(occurred({ occurredOn: '2026-11-19T04:30:00' })).toMatchObject({
      notes: ['Case opened', 'Occurred Nov 18, 2026, 22:30 CST'],
    });
    expect(occurred({ occurredOn: '2026-11-19T04:30:00', occurredTo: '2026-11-19T13:00:00' })).toMatchObject({
      notes: ['Case opened', 'Occurred Nov 18, 22:30 to Nov 19, 2026, 07:00 CST'],
    });
    expect(occurred({ occurredOn: '2026-11-19T04:30:00', isDeleted: true })).toMatchObject({ notes: ['Case opened'] });
    expect(cell('Where')).toMatchObject({ lines: ['100 Main St'], notes: ['Plano 75074'] });
    expect(cell('Where', { location: undefined })).toMatchObject({ lines: ['No location yet'] });
    expect(cell('Where', { location: notAllowed })).toMatchObject({ lines: ['Your role cannot read locations'] });
    expect(cell('Where', { location: failed })).toMatchObject({ lines: ['Could not be read'] });
    expect(cell('Where', { report: loading })).toEqual({ label: 'Where', loading: true });
    expect(cell('Where', { report: failed })).toMatchObject({ lines: ['Could not be read'] });
    // Its report's beat stands with the address, and only where that is shown (roadmap 1.12, D20).
    const report: CaseSources['report'] = read({
      isDeleted: false,
      areas: [
        { layerId: 'b', layerKind: 'Beat', layerName: 'Beats', method: 'Coordinates', areaCode: '11', areaName: '11' },
      ],
    });
    expect(JSON.stringify(cell('Where', { report }))).toContain('Beat 11');
    expect(JSON.stringify(cell('Where', { report, location: notAllowed }))).not.toContain('Beat 11');
  });
});
