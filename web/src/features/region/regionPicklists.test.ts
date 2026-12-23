// What the region's picklist screens work out (roadmap 3.11, PR 12): the list being edited, and what a publish does, in words.
import type { RegionPicklistEffect, RegionPicklistItem, RegionPicklistSummary } from './api';
import {
  byPicklistGroup,
  checkDraftItem,
  draftProblem,
  effectChanges,
  effectKeeps,
  listState,
  matchesPicklist,
  moveItem,
  publishedNotice,
  sameDraft,
} from './regionPicklists';

const item = (value: string, over: Partial<RegionPicklistItem> = {}): RegionPicklistItem => ({
  value,
  label: `${value} label`,
  isActive: true,
  published: true,
  cannotBeSwitchedOff: false,
  ...over,
});
const none: RegionPicklistEffect = {
  hasList: true,
  added: [],
  changed: [],
  switchedOff: [],
  keepsOwnLabel: [],
  stillOffered: [],
  keptOff: [],
  notForItsState: [],
  ownStops: [],
  ownItems: 0,
  ownItemsStop: 0,
  ownResumes: 0,
};
const summary = (type: string, over: Partial<RegionPicklistSummary> = {}): RegionPicklistSummary => ({
  type,
  name: type,
  description: 'Used on records.',
  groupKey: 'records',
  groupName: 'Records',
  published: false,
  locked: false,
  itemCount: 0,
  agenciesWithout: 0,
  ...over,
});

describe('the list being edited', () => {
  it('moves an item by one place and stops at either end', () => {
    const [a, b, c] = [item('A'), item('B'), item('C')];
    const items = [a, b, c];
    expect(moveItem(items, 2, -1)).toEqual([a, c, b]);
    expect(moveItem(items, 0, 1)).toEqual([b, a, c]);
    expect(moveItem(items, 0, -1)).toBe(items);
    expect(moveItem(items, 2, 1)).toBe(items);
    expect(items).toEqual([a, b, c]);
  });

  it('is changed by a label, a switch, an order or an item, and by nothing else', () => {
    const items = [item('A'), item('B')];
    expect(sameDraft(items, [item('A', { published: false }), item('B')])).toBe(true);
    expect(sameDraft(items, [item('B'), item('A')])).toBe(false);
    expect(sameDraft(items, [item('A', { label: 'X' }), item('B')])).toBe(false);
    expect(sameDraft(items, [item('A', { isActive: false }), item('B')])).toBe(false);
    expect(sameDraft(items, [item('A')])).toBe(false);
  });

  it('asks for a code no item has in any letter case, and for a label', () => {
    expect(checkDraftItem([item('County')], ' COUNTY ', 'x', true).value).toBe(
      'The list already has an item with that code.',
    );
    expect(checkDraftItem([], ' ', ' ', true)).toEqual({ value: 'Enter the code.', label: 'Enter the label.' });
    expect(checkDraftItem([item('County')], '', 'New label', false)).toEqual({});
  });

  it('can be published with one item on, and at most 500', () => {
    expect(draftProblem([item('A')])).toBeUndefined();
    expect(draftProblem([])).toMatch(/at least one item/);
    expect(draftProblem([item('A', { isActive: false })])).toMatch(/at least one item/);
    expect(draftProblem(Array.from({ length: 501 }, (_, i) => item(String(i))))).toMatch(/at most 500/);
  });
});

describe('what a publish does to an agency', () => {
  it('says nothing where nothing changes', () => {
    expect(effectChanges(none)).toEqual([]);
    expect(effectKeeps(none)).toEqual([]);
  });

  it('names the region’s items and counts the agency’s own', () => {
    expect(
      effectChanges({
        ...none,
        added: ['County jail'],
        changed: ['City holding'],
        switchedOff: ['Old jail'],
        ownStops: ['City holding'],
        ownItemsStop: 1,
        ownResumes: 2,
      }),
    ).toEqual([
      'Gets County jail.',
      'Changes to match: City holding.',
      'Stops offering Old jail.',
      'Its own wording or choice is put aside for City holding.',
      'One item the region’s list does not have is switched off.',
      '2 items go back to how they were before the lock.',
    ]);
    expect(
      effectKeeps({ ...none, keepsOwnLabel: ['A'], stillOffered: ['B'], keptOff: ['C'], notForItsState: ['D'] }),
    ).toEqual([
      'Keeps its own label for A.',
      'Still offers B, which the region has switched off.',
      'Has switched off C itself.',
      'Isn’t given D: for agencies of another state.',
    ]);
  });

  it('says an agency keeps items the region’s list does not have, which may be new ones under another code', () => {
    expect(effectKeeps({ ...none, ownItems: 1 })).toEqual(['Keeps one item the region’s list does not have.']);
    expect(effectKeeps({ ...none, ownItems: 3, added: ['County jail'] })).toEqual([
      'Keeps 3 items the region’s list does not have. If one of them is a new item under another code, it offers both: ask before you publish.',
    ]);
  });

  it('cuts a long list short and counts the rest', () => {
    const labels = Array.from({ length: 10 }, (_, i) => `Item ${i + 1}`);
    expect(effectChanges({ ...none, added: labels })).toEqual([
      'Gets Item 1, Item 2, Item 3, Item 4, Item 5, Item 6, Item 7, Item 8 and 2 more.',
    ]);
  });

  it('says afterwards how many lists changed, and leaves out the count while some were not reached', () => {
    expect(publishedNotice('Court', ['A'], [], false)).toBe('Court is published. One agency’s list changed.');
    expect(publishedNotice('Court', ['A', 'B'], [], true)).toBe(
      'The region no longer publishes Court. 2 agencies’ lists changed.',
    );
    expect(publishedNotice('Court', [], [], false)).toBe('Court is published. No agency’s list needed a change.');
    expect(publishedNotice('Court', ['A'], ['B'], false)).toBe('Court is published.');
  });
});

describe('the lists', () => {
  it('are grouped in the order they come, and found by name, group or use', () => {
    const lists = [summary('Court'), summary('Role', { groupKey: 'mni', groupName: 'Names' }), summary('Jail')];
    expect(byPicklistGroup(lists).map((g) => [g.name, g.lists.map((l) => l.type)])).toEqual([
      ['Records', ['Court', 'Jail']],
      ['Names', ['Role']],
    ]);
    expect(lists.filter((l) => matchesPicklist(l, ' names ')).map((l) => l.type)).toEqual(['Role']);
  });

  it('say how far each has got', () => {
    expect(listState(summary('Court'))).toBe('Not published: each agency has its own');
    expect(listState(summary('Court', { published: true, itemCount: 1 }))).toBe('One item');
    expect(listState(summary('Court', { published: true, itemCount: 4, agenciesWithout: 1 }))).toBe(
      'One agency’s list is behind',
    );
    expect(listState(summary('Court', { agenciesWithout: 2 }))).toBe('2 agencies’ lists are behind');
  });
});
