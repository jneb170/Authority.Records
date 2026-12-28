import {
  codeChanges,
  layerState,
  possibleParents,
  replacedBy,
  reportDays,
  shownVersion,
  versionDays,
} from './versions';
import { active, beats, districts, draft } from './testData';

describe('which days a version is in force on', () => {
  it.each([
    [draft, 'Draft, from Jan 1, 2027'],
    [active, 'In force since Jan 1, 2026'],
    [{ ...active, inForceThrough: '2026-12-31' }, 'In force from Jan 1, 2026 through Dec 31, 2026'],
    // Put in force ahead of its day, and one that has had its days: neither is in force, though both are Active or Superseded.
    [{ ...active, inForceToday: false, effectiveOn: '2027-03-01' }, 'Starts on Mar 1, 2027'],
    [{ ...active, inForceToday: false, inForceThrough: '2026-05-31' }, 'Jan 1, 2026 through May 31, 2026'],
    [{ ...active, inForceToday: false, replacedByVersionId: 'v9' }, 'Replaced, was to be from Jan 1, 2026'],
  ])('%#: %s', (version, words) => expect(versionDays(version)).toBe(words));
});

it('shows the version asked for, else the one in force, else the latest', () => {
  expect(shownVersion([draft, active], 'v2')).toBe(draft);
  expect(shownVersion([draft, active], undefined)).toBe(active);
  expect(shownVersion([draft, active], 'gone')).toBe(active);
  expect(shownVersion([draft], undefined)).toBe(draft);
  expect(shownVersion([], undefined)).toBeUndefined();
});

it('a draft takes the place of the version put in force from the same day, not of a draft or one already replaced', () => {
  const same = { ...draft, id: 'v3', effectiveOn: active.effectiveOn };
  expect(replacedBy(same, [same, active])).toBe(active);
  expect(replacedBy(same, [same, { ...active, replacedByVersionId: 'v8' }])).toBeUndefined();
  expect(replacedBy(draft, [draft, { ...draft, id: 'v4' }])).toBeUndefined();
});

it('the first boundaries place every older report too, so their days begin at the earliest there is', () => {
  expect(reportDays(active, [active, draft], '2026-12-26')).toEqual({ from: '1900-01-01', to: '2026-12-26' });
  const next = { ...active, id: 'v5', effectiveOn: '2026-06-01' };
  expect(reportDays(next, [active, next], '2026-12-26')).toEqual({ from: '2026-06-01', to: '2026-12-26' });
  expect(reportDays({ ...active, inForceThrough: '2026-05-31' }, [active, next], '2026-12-26').to).toBe('2026-05-31');
});

it('tells the codes a draft adds and leaves out, as people count them and whatever the letters’ case', () => {
  const areas = (...codes: string[]) => codes.map((code) => ({ code }));
  expect(codeChanges(areas('a1', '11', '2', '30'), areas('A1', '9', '30', '10'))).toEqual({
    added: ['2', '11'],
    gone: ['9', '10'],
  });
});

it('a layer cannot be within itself or what is within it', () => {
  const zones = { ...districts, id: 'z', name: 'Zones', parentLayerId: beats.id };
  const all = [beats, districts, zones];
  expect(possibleParents(all, districts)).toEqual([]);
  expect(possibleParents(all, beats)).toEqual([districts]);
  expect(possibleParents(all, undefined)).toEqual(all);
});

it('says whether a layer’s boundaries are in force', () => {
  expect(layerState(beats)).toBe('In force');
  expect(layerState({ ...beats, inForceVersionId: null })).toBe('Not in force yet');
  expect(layerState({ ...beats, inForceVersionId: null, versions: 0 })).toBe('No boundaries yet');
});
