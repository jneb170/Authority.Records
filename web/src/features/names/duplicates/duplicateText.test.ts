// The possible duplicate queue's words (classic retirement B9): a name and date of birth as the Blazor page showed them,
// the last scan's counts only when the server gives them (roadmap 1.3, D15), what Scan now did, and the page range.
import type { DuplicatePage } from './duplicatesApi';
import { birthDate, displayName, lastScanText, rangeText, scanText } from './duplicateText';
import { duplicatesSearch, duplicatesSearchOf, duplicatesView, mergeSearch } from './duplicatesSearch';

const page = (over: Partial<DuplicatePage> = {}): DuplicatePage => ({
  items: [],
  totalCount: 0,
  openCount: 0,
  lastScanCompletedAtUtc: '2026-12-01T15:00:00',
  lastNamesScanned: 12,
  lastPairsFound: 1,
  lastPairsClosed: 0,
  lastScanCountsWithheld: false,
  ...over,
});
const when = (utc: string) => `at ${utc}`;

describe('duplicateText', () => {
  it('names a person last name first and a business by its name', () => {
    expect(displayName({ lastOrBusinessName: 'Carter', firstName: 'Marcus', middleName: 'J' })).toBe(
      'Carter, Marcus J',
    );
    expect(displayName({ lastOrBusinessName: 'Acme Towing', firstName: null, middleName: null })).toBe('Acme Towing');
    expect(displayName({ lastOrBusinessName: null, firstName: null, middleName: null })).toBe('(no name)');
  });

  it('shows a date of birth as the calendar date it is', () => {
    expect(birthDate('1994-03-12T00:00:00')).toBe('03/12/1994');
    expect(birthDate(null)).toBeUndefined();
  });

  it("says the last scan's counts, or only when it ran when they are withheld", () => {
    expect(lastScanText(page(), when)).toBe(
      'Last scan at 2026-12-01T15:00:00: 12 names checked, 1 pair added, 0 taken off.',
    );
    expect(lastScanText(page({ lastScanCountsWithheld: true, lastNamesScanned: 0 }), when)).toBe(
      'Last scan at 2026-12-01T15:00:00.',
    );
    expect(lastScanText(page({ lastScanCompletedAtUtc: null }), when)).toMatch(/^The scan has not run yet\./);
  });

  it('says what a scan did, or that one was already running', () => {
    expect(scanText({ namesScanned: 1, pairsFound: 2, pairsClosed: 3, alreadyRunning: false })).toEqual({
      kind: 'success',
      text: 'Scan finished: 1 name checked, 2 pairs added, 3 taken off.',
    });
    expect(scanText({ namesScanned: 0, pairsFound: 0, pairsClosed: 0, alreadyRunning: true }).kind).toBe('info');
  });

  it('says the range a page shows', () => {
    expect(rangeText(1, 61)).toBe('1–25 of 61');
    expect(rangeText(3, 61)).toBe('51–61 of 61');
  });
});

describe('duplicatesSearch', () => {
  it('reads the tab and page, a bad value falling back to the queue', () => {
    expect(duplicatesView(duplicatesSearch.parse({}))).toEqual({ status: 'Open', page: 1 });
    expect(duplicatesView(duplicatesSearch.parse({ status: 'dismissed', page: 2 }))).toEqual({
      status: 'Dismissed',
      page: 2,
    });
    expect(duplicatesView(duplicatesSearch.parse({ status: 'Open', page: -1 }))).toEqual({ status: 'Open', page: 1 });
    expect(duplicatesView(duplicatesSearch.parse({ status: 'nonsense', page: 'x' }))).toEqual({
      status: 'Open',
      page: 1,
    });
  });

  it('writes a view back without its defaults', () => {
    expect(duplicatesSearchOf({ status: 'Open', page: 1 })).toEqual({ status: undefined, page: undefined });
    expect(duplicatesSearchOf({ status: 'Merged', page: 3 })).toEqual({ status: 'merged', page: 3 });
  });

  it("keeps only whole record numbers for the merge screen's pair", () => {
    expect(mergeSearch.parse({ first: 10000, second: 10002 })).toEqual({ first: 10000, second: 10002 });
    expect(mergeSearch.parse({ first: 0, second: 'x' })).toEqual({ first: undefined, second: undefined });
    expect(mergeSearch.parse({ first: 1.5 })).toEqual({ first: undefined, second: undefined });
  });
});
