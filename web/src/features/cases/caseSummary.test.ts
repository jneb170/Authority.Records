// The words of the case's header (roadmap 4.13 PR 2): the report's part of it only for a reader who may open the report,
// and nothing claimed of a list that may leave somebody out.
import type { Read, Source } from '../../components/sourceState';
import type { CaseDetail, CaseFilings } from './api';
import { caseSummary, type CaseSources, type CaseWords } from './caseSummary';
import { caseDetail, filings } from './fixtures';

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
const arrest = (name: string | null, nameId: string | null = `name-${name}`) =>
  ({ arrestId: `a-${name}`, nameId, name }) as never;
const arrests = (list: CaseFilings['arrests']) => read(filings({ arrests: list }));
const everything = (over: Partial<CaseSources> = {}): CaseSources => ({
  report: read({ isDeleted: false }),
  persons: people(victim('Patel, Priya')),
  nibrs: read({ victims: [], offenders: [], arrestees: [] } as never),
  location: read({ streetLine: '100 Main St', city: 'Plano', zip: '75074' } as never),
  filings: arrests([]),
  ...over,
});
const say = (over: Partial<CaseSources> = {}, detail: CaseDetail = caseDetail(), words: Partial<CaseWords> = {}) =>
  caseSummary(detail, everything(over), { readsNames: true, zone: 'America/Chicago', clock: '24h', ...words });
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
    const filed = arrests([arrest('Doyle, Kevin'), arrest('Doyle, Kevin'), arrest('Roe, Rick')]);
    expect(cell('Who', { filings: filed })).toMatchObject({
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

  it('says nothing of arrests that are none or not this reader’s to read', () => {
    expect(cell('Who')).toMatchObject({ notes: ['Victim'] });
    expect(cell('Who', { filings: arrests(null) })).toMatchObject({ notes: ['Victim'] });
    expect(cell('Who', { filings: failed })).toMatchObject({ notes: ['Victim', 'Arrests could not be read'] });
  });

  it('says a name it may not read is that, never "unidentified"', () => {
    const unnamed = { filings: arrests([arrest(null, 'n1')]) };
    expect(cell('Who', unnamed, caseDetail(), { readsNames: false })).toMatchObject({
      notes: ['Victim', 'Arrested: Your role cannot read names'],
    });
    expect(cell('Who', { filings: arrests([arrest(null, null)]) })).toMatchObject({
      notes: ['Victim', 'Arrested: no linked name'],
    });
  });

  it('says a hidden report is not shown, and still names the arrested the page lists', () => {
    expect(cell('Who', { ...hidden, filings: arrests([arrest('Doyle, Kevin')]) })).toEqual({
      label: 'Who',
      lines: ['The report is not shown to you'],
      muted: true,
      notes: ['Arrested: Doyle, Kevin'],
    });
    expect(cell('Where', hidden)).toMatchObject({ lines: ['The report is not shown to you'], muted: true });
  });

  it('says otherwise for a role that reads no incidents, and nothing of victims without records.read', () => {
    const role = { report: notAllowed, persons: notRead, nibrs: notRead, location: undefined };
    expect(cell('Who', role)).toMatchObject({ lines: ['Your role cannot read incidents'] });
    expect(cell('Where', role)).toMatchObject({ lines: ['Your role cannot read incidents'] });
    const noRecords = { persons: notAllowed, nibrs: notAllowed };
    expect(cell('Who', noRecords)).toBeUndefined();
    expect(cell('Who', { ...noRecords, filings: arrests([arrest('Doyle, Kevin')]) })).toEqual({
      label: 'Who',
      lines: ['Arrested: Doyle, Kevin'],
    });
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
    expect(cell('Who', { filings: loading })).toEqual(busy);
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
    expect(cell('Where')).toMatchObject({ lines: ['100 Main St'], notes: ['Plano 75074'] });
    expect(cell('Where', { location: undefined })).toMatchObject({ lines: ['No location yet'] });
    expect(cell('Where', { location: notAllowed })).toMatchObject({ lines: ['Your role cannot read locations'] });
    expect(cell('Where', { location: failed })).toMatchObject({ lines: ['Could not be read'] });
    expect(cell('Where', { report: loading })).toEqual({ label: 'Where', loading: true });
    expect(cell('Where', { report: failed })).toMatchObject({ lines: ['Could not be read'] });
  });
});
