// The words of the citation's header (roadmap 4.13 PR 2): each cell for what the server gave, and for what it did not.
import type { Read, Source } from '../../components/sourceState';
import type { Citation, RecordCharge } from './api';
import { citationSummary, type CitationSources } from './citationSummary';

const read = <T>(data: T): Read<T> => ({ status: 'read', data });
const loading: Source<never> = { status: 'loading' };
const failed: Source<never> = { status: 'failed' };
const notAllowed: Source<never> = { status: 'notAllowed' };

const charge = (offenseName: string) => ({ chargeId: offenseName, offenseName }) as RecordCharge;
const citation = (over: object = {}, offense: object = {}) =>
  ({
    isIssued: true,
    defendantName: 'Reyes, Ana (now)',
    courtAppearanceZone: 'CST',
    atTimeOfName: {
      nameType: 'Person',
      lastOrBusinessName: 'Reyes',
      firstName: 'Ana',
      dateOfBirth: '1990-11-21T00:00:00',
    },
    offenseDetails: {
      primaryViolationDescription: 'Speeding 15 over',
      courtAppearanceDateTime: '2026-12-15T09:00:00',
      ...offense,
    },
    ...over,
  }) as unknown as Citation;
const noPrimary = citation({}, { primaryViolationDescription: ' ' });
const everything = (over: Partial<CitationSources> = {}): CitationSources => ({
  charges: read([charge('Speeding')]),
  court: read('Municipal Court'),
  location: read({ streetLine: '100 Main St', city: 'Plano', zip: '75074' } as never),
  ...over,
});
const say = (of = citation(), over: Partial<CitationSources> = {}) =>
  citationSummary(of, everything(over), { issuedAt: 'Nov 20, 2026, 14:05 CST', timeDisplayFormat: '24h' });
const cell = (label: string, of = citation(), over: Partial<CitationSources> = {}) =>
  say(of, over).cells.find((c) => c.label === label);

describe('the citation’s header', () => {
  it('is headed by the primary violation, else the first charge', () => {
    expect(say(citation(), { charges: loading }).headline).toBe('Speeding 15 over');
    expect(say(noPrimary).headline).toBe('Speeding');
    expect(say(noPrimary, { charges: read([charge('a'), charge('b'), charge('c')]) }).headline).toBe('a + 2 more');
    expect(say(noPrimary, { charges: read([]) }).headline).toBe('No violation listed yet');
    expect(say(noPrimary, { charges: loading }).headline).toBe('Loading the violation…');
  });

  it('says why a violation cannot be named, never that there is none', () => {
    expect(say(noPrimary, { charges: notAllowed })).toMatchObject({
      headline: 'No primary violation listed',
      sentence: 'Your role cannot read charges, so they are not shown.',
    });
    expect(say(noPrimary, { charges: failed }).sentence).toBe('The charges could not be read.');
  });

  it('names the defendant from the copy made then alone, as the Defendant part does', () => {
    expect(cell('Who')).toMatchObject({ lines: ['Reyes, Ana'], notes: ['Born Nov 21, 1990'] });
    // The name index's own name comes to a reader without name.read too, so it is not used.
    expect(cell('Who', citation({ atTimeOfName: null }))).toMatchObject({
      lines: ['No defendant recorded'],
      muted: true,
      notes: [],
    });
    const business = { nameType: 'Business', lastOrBusinessName: 'Acme Hauling', dateOfBirth: null };
    expect(cell('Who', citation({ atTimeOfName: business }))).toMatchObject({
      lines: ['Acme Hauling'],
      notes: ['Business'],
    });
    expect(cell('Who', citation({ atTimeOfName: { nameType: 'Person', lastOrBusinessName: 'Reyes' } }))).toMatchObject({
      notes: ['Date of birth not recorded'],
    });
  });

  it('says when to appear, on the court’s own clock, and at which court', () => {
    expect(cell('What')).toMatchObject({ lines: ['Appear by Dec 15, 2026, 09:00 CST'], notes: ['Municipal Court'] });
    expect(cell('What', citation({}, { courtAppearanceDateTime: null }), { court: undefined })).toMatchObject({
      lines: ['No court date'],
      muted: true,
      notes: ['No court recorded'],
    });
    expect(cell('What', citation(), { court: notAllowed })).toMatchObject({ notes: ['Court not available'] });
    expect(cell('What', citation(), { court: failed })).toMatchObject({ notes: ['Court not available'] });
    expect(cell('What', citation(), { court: loading })).toMatchObject({ notes: ['Loading the court…'] });
  });

  it('counts the charges beside a primary violation, which can be one of them', () => {
    const three = { charges: read([charge('a'), charge('b'), charge('c')]) };
    expect(cell('What', citation(), three)).toMatchObject({ notes: ['Municipal Court', '3 charges'] });
    expect(cell('What', noPrimary, three)).toMatchObject({ notes: ['Municipal Court'] });
  });

  it('says when it was issued, or that the date is only its own', () => {
    expect(cell('When')).toEqual({ label: 'When', lines: ['Nov 20, 2026, 14:05 CST'], notes: ['Issued'] });
    expect(cell('When', citation({ isIssued: false }))).toMatchObject({ notes: ['Issue date'] });
  });

  it('says where, with the officer’s own words of it, which need no location', () => {
    const written = citation({}, { occurredAtText: 'Northbound at Park' });
    expect(cell('Where', written)).toMatchObject({
      lines: ['100 Main St'],
      notes: ['Plano 75074', 'Northbound at Park'],
    });
    expect(cell('Where', written, { location: undefined })).toEqual({ label: 'Where', lines: ['Northbound at Park'] });
    expect(cell('Where', written, { location: notAllowed })).toMatchObject({
      lines: ['Your role cannot read locations'],
      notes: ['Northbound at Park'],
    });
    expect(cell('Where', citation(), { location: undefined })).toMatchObject({ lines: ['No location yet'] });
    expect(cell('Where', citation(), { location: failed })).toMatchObject({ lines: ['Could not be read'] });
    expect(cell('Where', citation(), { location: loading })).toEqual({ label: 'Where', loading: true });
    // Its beat stands with the address, and only where that is shown (roadmap 1.12, D20).
    const placed = citation({
      areas: [
        { layerId: 'b', layerKind: 'Beat', layerName: 'Beats', method: 'Coordinates', areaCode: '11', areaName: '11' },
      ],
    });
    expect(JSON.stringify(cell('Where', placed))).toContain('Beat 11');
    expect(JSON.stringify(cell('Where', placed, { location: notAllowed }))).not.toContain('Beat 11');
  });
});
