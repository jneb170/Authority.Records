// The Picklists screens' pure logic: finding a list, grouping the lists, and the items' filter and add form. The server is
// the authority on every rule; the checks here only save a round trip for what it would refuse anyway (a blank code or
// label, one over its width: CreatePicklistItemCommandValidator), and its refusals still show as they come.
import type { PicklistItem, PicklistList } from './api';

/** Whether a list matches the typed search: its name, type key, description, group or tag, ignoring case. */
export function matchesList(list: PicklistList, term: string): boolean {
  const t = term.trim().toLowerCase();
  if (!t) return true;
  return [list.displayName, list.type, list.description, list.groupName, list.groupTag].some((v) =>
    v.toLowerCase().includes(t),
  );
}

export interface ListGroup {
  key: string;
  name: string;
  description: string;
  lists: PicklistList[];
}

/** The lists in their groups, keeping the server's order (groups in order, each group's lists by name). */
export function groupLists(lists: PicklistList[]): ListGroup[] {
  const groups: ListGroup[] = [];
  for (const list of lists) {
    let group = groups.find((g) => g.key === list.groupKey);
    if (!group) {
      group = { key: list.groupKey, name: list.groupName, description: list.groupDescription, lists: [] };
      groups.push(group);
    }
    group.lists.push(list);
  }
  return groups;
}

/**
 * The list a route's type names, found ignoring case (`/admin/picklists/race` opens Race; the classic page showed an
 * empty list for it), so a typed or old address still finds its list, and the screen uses the server's spelling from
 * then on.
 */
export const findList = (lists: PicklistList[], type: string) =>
  lists.find((l) => l.type.toLowerCase() === type.toLowerCase());

/** A long list (vehicle makes run past ten thousand) gets a filter, and the table shows at most this many rows. */
export const itemFilterThreshold = 25;
export const maxItemRows = 200;

/** The items matching the filter, by code or label, ignoring case, in display order. */
export function matchingItems(items: PicklistItem[], filter: string): PicklistItem[] {
  const f = filter.trim().toLowerCase();
  const sorted = [...items].sort((a, b) => a.sortOrder - b.sortOrder);
  return f ? sorted.filter((i) => i.value.toLowerCase().includes(f) || i.label.toLowerCase().includes(f)) : sorted;
}

/** CreatePicklistItemCommandValidator's widths. */
export const itemLimits = { value: 100, label: 200 };

export interface ItemFields {
  value: string;
  label: string;
  sortOrder: string;
}

export type ItemErrors = Partial<Record<keyof ItemFields, string>>;

/** A whole number, as the order field takes it: optional sign and digits only, within a 32-bit integer. */
export function parseOrder(text: string): number | undefined {
  const t = text.trim();
  if (!/^[+-]?\d{1,10}$/.test(t)) return undefined;
  const n = Number(t);
  return n >= -2147483648 && n <= 2147483647 ? n : undefined;
}

/** The add form's checks (`isNew`) or the change form's (no code: a code never changes). */
export function checkItem(fields: ItemFields, isNew: boolean): ItemErrors {
  const errors: ItemErrors = {};
  if (isNew) {
    if (!fields.value.trim()) errors.value = 'Enter the code.';
    else if (fields.value.trim().length > itemLimits.value)
      errors.value = `The code can be at most ${itemLimits.value} characters.`;
  }
  if (!fields.label.trim()) errors.label = 'Enter the label.';
  else if (fields.label.trim().length > itemLimits.label)
    errors.label = `The label can be at most ${itemLimits.label} characters.`;
  if (parseOrder(fields.sortOrder) === undefined) errors.sortOrder = 'Enter the order as a whole number, such as 10.';
  return errors;
}

/** The place a new item takes by default: after the last one. */
export const nextOrder = (items: PicklistItem[]) =>
  items.length === 0 ? 0 : Math.max(...items.map((i) => i.sortOrder)) + 1;
