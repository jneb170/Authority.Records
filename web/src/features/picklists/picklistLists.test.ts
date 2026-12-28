// The Picklists screens' pure logic: the search, the groups in the server's order, a type found ignoring case, the items'
// filter, and the add and change forms' checks (the server's own, CreatePicklistItemCommandValidator, stays the authority).
import type { PicklistItem, PicklistList } from './api';
import { checkItem, findList, groupLists, matchesList, matchingItems, nextOrder, parseOrder } from './picklistLists';

const list = (type: string, over: Partial<PicklistList> = {}): PicklistList => ({
  type,
  displayName: type,
  description: `${type} values`,
  groupKey: 'mni',
  groupName: 'Master Name Index',
  groupDescription: 'Person descriptors',
  groupTag: 'MNI',
  ncicTable: null,
  fromRegion: false,
  regionLocked: false,
  missingDefaults: [],
  ...over,
});

const item = (value: string, sortOrder: number, over: Partial<PicklistItem> = {}): PicklistItem => ({
  id: value,
  jurisdictionId: 'j',
  agencyId: 'a',
  picklistType: 'Race',
  value,
  label: `${value} label`,
  sortOrder,
  isActive: true,
  isSystemDefault: false,
  cannotBeSwitchedOff: false,
  ...over,
});

describe('the picklists search', () => {
  it('matches the name, the type key, the description, the group and its tag, ignoring case and spaces around', () => {
    const eye = list('EyeColor', { displayName: 'Eye Color', description: 'Physical description entry' });
    expect(matchesList(eye, '')).toBe(true);
    expect(matchesList(eye, '  eye col ')).toBe(true);
    expect(matchesList(eye, 'eyecolor')).toBe(true);
    expect(matchesList(eye, 'PHYSICAL')).toBe(true);
    expect(matchesList(eye, 'name index')).toBe(true);
    expect(matchesList(eye, 'mni')).toBe(true);
    expect(matchesList(eye, 'court')).toBe(false);
  });

  it('keeps the server order: groups as they first come, each group in its lists order', () => {
    const groups = groupLists([
      list('Court', { groupKey: 'records', groupName: 'Records' }),
      list('ArrestType', { groupKey: 'records', groupName: 'Records' }),
      list('Race'),
      list('Sex'),
    ]);
    expect(groups.map((g) => [g.key, g.lists.map((l) => l.type)])).toEqual([
      ['records', ['Court', 'ArrestType']],
      ['mni', ['Race', 'Sex']],
    ]);
  });

  it('finds the list a type names ignoring case, and nothing for a type that is not one', () => {
    const lists = [list('EyeColor'), list('Race')];
    expect(findList(lists, 'eyecolor')?.type).toBe('EyeColor');
    expect(findList(lists, 'RACE')?.type).toBe('Race');
    expect(findList(lists, 'Eye')).toBeUndefined();
  });
});

describe('the items', () => {
  it('are in display order, filtered by code or label ignoring case', () => {
    const items = [item('W', 3), item('B', 1, { label: 'Black' }), item('A', 2, { label: 'Asian' })];
    expect(matchingItems(items, '').map((i) => i.value)).toEqual(['B', 'A', 'W']);
    expect(matchingItems(items, 'bla').map((i) => i.value)).toEqual(['B']);
    expect(matchingItems(items, ' w ').map((i) => i.value)).toEqual(['W']);
  });

  it('put a new item after the last one', () => {
    expect(nextOrder([])).toBe(0);
    expect(nextOrder([item('A', 4), item('B', 9), item('C', -2)])).toBe(10);
  });
});

describe('the item form', () => {
  it('takes a whole number for the order, and nothing else', () => {
    expect(parseOrder(' 10 ')).toBe(10);
    expect(parseOrder('-3')).toBe(-3);
    expect(parseOrder('+7')).toBe(7);
    expect(parseOrder('1.5')).toBeUndefined();
    expect(parseOrder('1e3')).toBeUndefined();
    expect(parseOrder('')).toBeUndefined();
    expect(parseOrder('2147483648')).toBeUndefined();
    expect(parseOrder('2147483647')).toBe(2147483647);
  });

  it('asks for a code only when adding, and a label and an order always, within the widths', () => {
    expect(checkItem({ value: '', label: '', sortOrder: 'x' }, true)).toEqual({
      value: 'Enter the code.',
      label: 'Enter the label.',
      sortOrder: 'Enter the order as a whole number, such as 10.',
    });
    expect(checkItem({ value: '', label: 'On view', sortOrder: '1' }, false)).toEqual({});
    expect(checkItem({ value: 'x'.repeat(101), label: 'y'.repeat(201), sortOrder: '1' }, true)).toEqual({
      value: 'The code can be at most 100 characters.',
      label: 'The label can be at most 200 characters.',
    });
    expect(checkItem({ value: 'ONV', label: 'On view', sortOrder: '0' }, true)).toEqual({});
  });
});
