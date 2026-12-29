import { describe, expect, it } from 'vitest';
import { Permissions } from '../auth/permissions';
import { visibleNavigation } from './navigation';
import { isPaletteKey, paletteHint, paletteItems, type PaletteLink } from './paletteItems';

const all = visibleNavigation(Object.values(Permissions), false);
const some = visibleNavigation([Permissions.recordsRead, Permissions.incidentRead], false);

/** The choices off a record, where every one is a link. */
const links = (sections: typeof all, text: string) => paletteItems(sections, text) as PaletteLink[];

describe('paletteItems', () => {
  const to = (sections: typeof all, text: string) => links(sections, text).map((i) => i.to);

  it('offers only screens of the navigation, filtered by the typed text', () => {
    const labels = paletteItems(some, '').map((i) => i.label);
    expect(labels).toEqual(['Home', 'Search', 'Incidents', 'My settings', 'Help']);
    expect(to(all, 'arrest')).toEqual(['/arrests', '/search']);
    expect(to(some, 'arrest')).toEqual(['/search']);
  });
  it('offers classic-view screens never (they have no route here)', () => {
    expect(links(all, '').every((i) => i.to.startsWith('/'))).toBe(true);
    expect(to(all, 'Nicknames')).toEqual(['/search']);
  });
  it('turns a record number into by-number routes for the types the user may read', () => {
    expect(to(all, '12345')).toEqual([
      '/incidents/by-number/12345',
      '/arrests/by-number/12345',
      '/citations/by-number/12345',
      '/names/by-number/12345',
      '/locations/by-number/12345',
      '/protection-orders/by-number/12345',
      '/warrants/by-number/12345',
      '/field-contacts/by-number/12345',
      '/search',
    ]);
    expect(to(some, ' 007 ')).toEqual(['/incidents/by-number/7', '/search']);
    expect(to(some, '42')).toEqual(['/incidents/by-number/42']);
  });
  it('offers a new report, after the screens, to somebody who may write one', () => {
    const offered = (text: string, may: boolean) =>
      paletteItems(some, text, [], [], may)
        .filter((i) => i.kind === 'screen')
        .map((i) => i.label);
    expect(offered('', true)).toEqual(['Home', 'Search', 'Incidents', 'My settings', 'Help', 'New incident report']);
    // "incidents" still opens the list on Enter, and "new" finds the report alone.
    expect(offered('incident', true)).toEqual(['Incidents', 'New incident report']);
    expect(offered('new', true)).toEqual(['New incident report']);
    expect(offered('new', false)).toEqual([]);
    expect(offered('42', true)).toEqual([]);
    const item = paletteItems(some, 'new', [], [], true)[0];
    expect(item).toMatchObject({ to: '/incidents/start' });
  });
  it('does not treat a number too long to be exact as a record number', () => {
    expect(to(all, '1234567890123456')).toEqual(['/search']);
  });
});

describe('the open screen’s sections (roadmap 1.23 D18)', () => {
  const report = [
    { id: 'sec-narratives', label: 'Narratives' },
    { id: 'sec-vehicles', label: 'Vehicles', errors: 2 },
  ];
  const kinds = (text: string) => paletteItems(all, text, report).map((i) => `${i.kind} ${i.label}`);

  it('are offered on a record, filtered by the typed text, and none elsewhere', () => {
    const offered = paletteItems(all, '', report).filter((i) => i.kind === 'section');
    expect(offered).toEqual([
      { key: 'section:sec-narratives', label: 'Narratives', kind: 'section', sectionId: 'sec-narratives' },
      { key: 'section:sec-vehicles', label: 'Vehicles', kind: 'section', sectionId: 'sec-vehicles' },
    ]);
    expect(paletteItems(all, 'narratives', report).filter((i) => i.kind === 'section')).toHaveLength(1);
    expect(paletteItems(all, '').some((i) => i.kind === 'section')).toBe(false);
  });
  it('never shadow a screen of the same name, which stays the first choice, and come before the search', () => {
    expect(kinds('vehicles')).toEqual([
      'screen Vehicles',
      'section Vehicles',
      'search Search all records for “vehicles”',
    ]);
  });
  it('are not offered for a record number', () => {
    expect(paletteItems(all, '10000', report).some((i) => i.kind === 'section')).toBe(false);
  });
});

describe('the search item (roadmap 1.14)', () => {
  const search = (sections: typeof all, text: string) => links(sections, text).find((i) => i.kind === 'search');

  it('appears once 3 letters or digits are typed, not at 2', () => {
    expect(search(all, 'jo')).toBeUndefined();
    expect(search(all, ' j-o ')).toBeUndefined();
    expect(search(all, 'joh')).toMatchObject({ to: '/search', label: 'Search all records for “joh”' });
    expect(search(all, '26-')).toBeUndefined();
    expect(search(all, 'Íñé')).toBeDefined();
  });
  it('comes after the screen and record-number items, last', () => {
    // Names and Possible duplicate names (classic retirement B9).
    expect(paletteItems(all, 'names').map((i) => i.kind)).toEqual(['screen', 'screen', 'search']);
    expect(paletteItems(all, 'nibrs').map((i) => i.kind)).toEqual(['screen', 'screen', 'search']);
    expect(paletteItems(all, '10000').at(-1)?.kind).toBe('search');
  });
  it('carries the term, trimmed, for the history state, and puts nothing of it in the route', () => {
    const item = search(all, '  Doyle, Kevin  ');
    expect(item?.term).toBe('Doyle, Kevin');
    expect(item?.to).toBe('/search');
  });
  it('is offered only to a user whose navigation has the search screen (records.read)', () => {
    const noSearch = visibleNavigation([Permissions.incidentRead], false);
    expect(search(noSearch, 'doyle')).toBeUndefined();
    expect(search(noSearch, '10000')).toBeUndefined();
  });
  it('is not offered for a term longer than the search takes', () => {
    expect(search(all, 'a'.repeat(100))).toBeDefined();
    expect(search(all, 'a'.repeat(101))).toBeUndefined();
  });
});

describe('isPaletteKey', () => {
  const e = (o: object) => ({ key: 'k', ctrlKey: false, metaKey: false, altKey: false, shiftKey: false, ...o });
  it('is Ctrl+K, or Cmd+K on a Mac, and nothing else', () => {
    expect(isPaletteKey(e({ ctrlKey: true }), false)).toBe(true);
    expect(isPaletteKey(e({ metaKey: true, key: 'K' }), false)).toBe(false);
    expect(isPaletteKey(e({ metaKey: true, key: 'K' }), true)).toBe(true);
    expect(isPaletteKey(e({ ctrlKey: true }), true)).toBe(false);
    expect(isPaletteKey(e({}), false)).toBe(false);
    expect(isPaletteKey(e({ ctrlKey: true, shiftKey: true }), false)).toBe(false);
    expect(isPaletteKey(e({ ctrlKey: true, key: 'j' }), false)).toBe(false);
  });
});

it('shows the key as the platform has it', () => {
  expect(paletteHint(true)).toBe('⌘ K');
  expect(paletteHint(false)).toBe('Ctrl K');
});
