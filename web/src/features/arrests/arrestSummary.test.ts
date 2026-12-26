// The words of the arrest's header (roadmap 4.13 PR 2): each cell for what the server gave, and for what it did not.
import type { SummaryCell } from '../../components/RecordSummary';
import type { Read, Source } from '../../components/sourceState';
import type { Arrest, RecordCharge } from './api';
import { arrestSummary, type ArrestSources, type ArrestWords } from './arrestSummary';
import { mostPressingLine } from './custodyClocks';
import {
  at,
  custodyRecord,
  instant,
  juvenileRecord,
  magistrateClock,
  parentClock,
  processingClock,
  releaseClock,
} from './custodyFixtures';

const read = <T>(data: T): Read<T> => ({ status: 'read', data });
const loading: Source<never> = { status: 'loading' };
const failed: Source<never> = { status: 'failed' };
const notAllowed: Source<never> = { status: 'notAllowed' };

const charge = (offenseName: string) => ({ chargeId: offenseName, offenseName }) as RecordCharge;
const arrest = (copy: object | null = {}, over: object = {}) =>
  ({
    recordNumber: 30001,
    arrestedAt: '2026-11-20T08:00:00',
    primaryMugshotUrl: null,
    atTimeOfName: copy && {
      nameType: 'Person',
      lastOrBusinessName: 'Doe',
      dateOfBirth: '1990-11-21T00:00:00',
      ...copy,
    },
    ...over,
  }) as unknown as Arrest;
const everything = (over: Partial<ArrestSources> = {}): ArrestSources => ({
  charges: read([charge('Robbery')]),
  custody: read(custodyRecord({ answer: 'Jail' })),
  sex: read('Male'),
  location: read({ streetLine: '100 Main St', city: 'Plano', zip: '75074' } as never),
  ...over,
});
const words = (over: Partial<ArrestWords> = {}): ArrestWords => ({
  name: 'Doe, John',
  arrestedAt: 'Nov 20, 2026, 08:00 CST',
  clock: undefined,
  timeDisplayFormat: '24h',
  ...over,
});
const cell = (label: string, sources: Partial<ArrestSources> = {}, of = arrest(), say: Partial<ArrestWords> = {}) =>
  arrestSummary(of, everything(sources), words(say)).cells.find((c) => c.label === label);
const headline = (charges: ArrestSources['charges']) =>
  arrestSummary(arrest(), everything({ charges }), words()).headline;
const notes = (c: SummaryCell | undefined) => (c && !c.loading ? c.notes : undefined);

describe('the arrest’s header', () => {
  it('is headed by the first charge, in the arrest’s own order, and says why there is none', () => {
    expect(headline(read([charge('Robbery')]))).toBe('Robbery');
    expect(headline(read([charge('Theft'), charge('Robbery'), charge('Evading')]))).toBe('Theft + 2 more');
    expect(headline(read([]))).toBe('No charge listed yet');
    expect(headline(loading)).toBe('Loading the charge…');
    expect(headline(notAllowed)).toBe('Arrest report');
    expect(headline(failed)).toBe('Arrest report');
  });

  it('says who, with their age at the arrest and sex from the copy made then', () => {
    expect(cell('Who')).toMatchObject({ lines: ['Doe, John'], muted: false, notes: ['Age 35 at arrest, Male'] });
    expect(notes(cell('Who', { sex: undefined }, arrest({ dateOfBirth: null })))).toEqual([
      'Age not recorded, sex not recorded',
    ]);
    expect(notes(cell('Who', { sex: notAllowed }))).toEqual(['Age 35 at arrest, sex not available']);
    expect(notes(cell('Who', { sex: failed }))).toEqual(['Age 35 at arrest, sex not available']);
    expect(notes(cell('Who', {}, arrest({ nameType: 'Business' })))).toEqual(['Business']);
    // No copy: nothing is said of either.
    expect(cell('Who', {}, arrest(null))).toMatchObject({ lines: ['Doe, John'], notes: [] });
    expect(cell('Who', {}, arrest(null), { name: undefined })).toMatchObject({
      lines: ['No linked name'],
      muted: true,
    });
    // Linked, and the server sent no name: never "none".
    expect(cell('Who', {}, arrest(null, { nameId: 'n1' }), { name: undefined })).toMatchObject({
      lines: ['Name not shown to you'],
      muted: true,
    });
  });

  it('keeps the mugshot, named for a screen reader', () => {
    const of = arrest({}, { primaryMugshotUrl: '/m/1' });
    expect(cell('Who', {}, of)).toMatchObject({ image: { src: '/m/1', alt: 'Mugshot of Doe, John' } });
    expect(cell('Who', {}, of, { name: undefined })).toMatchObject({ image: { alt: 'Mugshot of Arrest #30001' } });
  });

  it('counts the charges, and never says none where they are not known', () => {
    expect(cell('What')).toMatchObject({ lines: ['1 charge'], muted: false });
    expect(cell('What', { charges: read([charge('a'), charge('b')]) })).toMatchObject({ lines: ['2 charges'] });
    expect(cell('What', { charges: read([]) })).toMatchObject({ lines: ['No charges listed'], muted: true });
    expect(cell('What', { charges: notAllowed })).toMatchObject({
      lines: ['Your role cannot read charges'],
      notes: ['Taken to jail'],
    });
    expect(cell('What', { charges: failed })).toMatchObject({ lines: ['Could not be read'], muted: true });
    expect(cell('What', { charges: loading })).toEqual({ label: 'What', loading: true });
    expect(cell('What', { custody: loading })).toEqual({ label: 'What', loading: true });
  });

  it('says where the person is only from the custody answer: no clock is not a release', () => {
    expect(notes(cell('What', { custody: read(custodyRecord()) }))).toEqual(['Where the person went is not recorded']);
    expect(notes(cell('What', { custody: failed }))).toEqual(['Custody could not be read']);
    const released = custodyRecord({ answer: 'Jail', releasedAt: at('2026-11-21T09:00') });
    expect(notes(cell('What', { custody: read(released) }))).toEqual([
      'Taken to jail',
      'Released at Nov 21, 2026, 09:00 CST',
    ]);
  });

  it('gives an overdue clock its words and its mark, and a running one its words', () => {
    const now = instant('2026-11-21T09:00');
    const clock = mostPressingLine([magistrateClock(), releaseClock()], now, '24h');
    expect(clock?.kind).toBe('release');
    expect(notes(cell('What', {}, arrest(), { clock }))).toEqual([
      'Taken to jail',
      { flag: 'Past the limit', text: clock?.text, tone: 'past' },
    ]);
    const running = mostPressingLine([magistrateClock()], now, '24h');
    expect(notes(cell('What', {}, arrest(), { clock: running }))?.[1]).toBe(running?.text);
    const due = mostPressingLine([magistrateClock()], instant('2026-11-22T03:00'), '24h');
    expect(notes(cell('What', {}, arrest(), { clock: due }))?.[1]).toMatchObject({ flag: 'Due soon', tone: 'due' });
  });

  it('says a juvenile’s custody by the same rules', () => {
    const clock = mostPressingLine([parentClock({ state: 'past' })], instant('2026-11-20T11:00'), '24h');
    const said = notes(cell('What', { custody: read(juvenileRecord()) }, arrest(), { clock }));
    expect(said).toEqual([
      'Where the person went is not recorded',
      { flag: 'Not told yet', text: clock?.text, tone: 'past' },
      'Your agency points this out after 2 hours.',
    ]);
  });

  it('says what a juvenile’s time at the office is counted from where nobody recorded that they are there', () => {
    const clock = mostPressingLine([processingClock()], instant('2026-11-20T11:00'), '24h', {
      officeFrom: 'unanswered',
    });
    expect(notes(cell('What', { custody: read(juvenileRecord()) }, arrest(), { clock }))).toEqual([
      'Where the person went is not recorded',
      clock?.text,
      expect.stringContaining('counts from the arrest as if they were at the processing office'),
    ]);
  });

  it('says when as the page words it, a time not known included, and where from the location alone', () => {
    expect(cell('When', {}, arrest(), { arrestedAt: 'Nov 20, 2026, time unknown' })).toEqual({
      label: 'When',
      lines: ['Nov 20, 2026, time unknown'],
      notes: ['Arrested'],
    });
    expect(cell('Where')).toMatchObject({ lines: ['100 Main St'], notes: ['Plano 75074'] });
    expect(cell('Where', { location: undefined })).toMatchObject({ lines: ['No location yet'] });
    expect(cell('Where', { location: notAllowed })).toMatchObject({ lines: ['Your role cannot read locations'] });
    expect(cell('Where', { location: failed })).toMatchObject({ lines: ['Could not be read'] });
    expect(cell('Where', { location: loading })).toEqual({ label: 'Where', loading: true });
    // Its beat stands with the address, and only where that is shown (roadmap 1.12, D20).
    const areas = [
      { layerId: 'b', layerKind: 'Beat', layerName: 'Beats', method: 'Coordinates', areaCode: '11', areaName: '11' },
    ];
    expect(notes(cell('Where', {}, arrest({}, { areas })))).toContain('Beat 11');
    expect(notes(cell('Where', { location: notAllowed }, arrest({}, { areas }))) ?? []).not.toContain('Beat 11');
  });
});

describe('the clock to read first', () => {
  const now = instant('2026-11-20T12:00');
  const first = (...clocks: Parameters<typeof mostPressingLine>[0]) => mostPressingLine(clocks, now, '24h')?.kind;

  it('goes by state: past, due, running, waiting, met late', () => {
    const past = magistrateClock({ kind: 'a', state: 'past', dueAt: at('2026-11-20T11:00') });
    const due = magistrateClock({ kind: 'b', state: 'due' });
    const running = magistrateClock({ kind: 'c' });
    const waiting = magistrateClock({ kind: 'd', state: 'waiting' });
    const late = magistrateClock({ kind: 'e', state: 'metLate', endedAt: at('2026-11-23T08:00') });
    expect(first(late, waiting, running, due, past)).toBe('a');
    expect(first(late, waiting, running, due)).toBe('b');
    expect(first(late, waiting, running)).toBe('c');
    expect(first(late, waiting)).toBe('d');
    expect(first(late)).toBe('e');
  });

  it('puts a passed limit before the agency’s own reminder that a parent is told, which always ends first', () => {
    const late = instant('2026-11-20T15:00');
    const pick = (now: number) => mostPressingLine([parentClock(), processingClock()], now, '24h')?.kind;
    expect(pick(late)).toBe('processing');
    // While the office's hours still run, the reminder that has passed is the one to read.
    expect(pick(instant('2026-11-20T11:00'))).toBe('parent-told');
  });

  it('within a state takes the one due first, one with no limit last, and none that was met', () => {
    expect(first(magistrateClock(), releaseClock())).toBe('release');
    expect(first(magistrateClock({ dueAt: null, warnAt: null }), releaseClock())).toBe('release');
    expect(first(magistrateClock({ state: 'met', endedAt: at('2026-11-20T10:00') }))).toBeUndefined();
  });
});
