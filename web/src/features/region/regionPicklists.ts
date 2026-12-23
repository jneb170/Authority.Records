// What the region's picklist screens work out for themselves (roadmap 3.11, PR 12, D31): the list being edited, and in plain
// words what publishing it does to each agency. The server decides both again.
import type { RegionPicklistAgency, RegionPicklistEffect, RegionPicklistItem, RegionPicklistSummary } from './api';

export const picklistLimits = { value: 100, label: 200, items: 500 } as const;

const counted = (n: number, one: string, many: string) => (n === 1 ? one : `${n} ${many}`);

/** The list as the screen edits it. An item keeps `published`, so one that agencies already have can't be taken out. */
export type DraftItem = RegionPicklistItem;

export const byPicklistGroup = (lists: RegionPicklistSummary[]) => {
  const groups: { key: string; name: string; lists: RegionPicklistSummary[] }[] = [];
  for (const list of lists) {
    const group = groups.find((g) => g.key === list.groupKey);
    if (group) group.lists.push(list);
    else groups.push({ key: list.groupKey, name: list.groupName, lists: [list] });
  }
  return groups;
};

export function matchesPicklist(list: RegionPicklistSummary, term: string) {
  const wanted = term.trim().toLowerCase();
  return [list.name, list.type, list.description, list.groupName].some((t) => t.toLowerCase().includes(wanted));
}

/** A card's line: how long the list is, or which agencies a publish or a withdrawal has still to reach. */
export function listState(list: RegionPicklistSummary) {
  const behind = counted(list.agenciesWithout, 'One agency’s list is', 'agencies’ lists are');
  if (list.agenciesWithout) return `${behind} behind`;
  return list.published ? counted(list.itemCount, 'One item', 'items') : 'Not published: each agency has its own';
}

export const sameDraft = (a: DraftItem[], b: DraftItem[]) =>
  a.length === b.length &&
  a.every((item, i) => item.value === b[i]?.value && item.label === b[i]?.label && item.isActive === b[i]?.isActive);

export function moveItem(items: DraftItem[], from: number, by: -1 | 1): DraftItem[] {
  const to = from + by;
  const moved = items[from];
  if (!moved || to < 0 || to >= items.length) return items;
  const next = items.filter((_, i) => i !== from);
  next.splice(to, 0, moved);
  return next;
}

export type DraftErrors = { value?: string; label?: string };

export function checkDraftItem(items: DraftItem[], value: string, label: string, isNew: boolean): DraftErrors {
  const errors: DraftErrors = {};
  const code = value.trim();
  if (isNew) {
    if (!code) errors.value = 'Enter the code.';
    else if (items.some((i) => i.value.toLowerCase() === code.toLowerCase()))
      errors.value = 'The list already has an item with that code.';
  }
  if (!label.trim()) errors.label = 'Enter the label.';
  return errors;
}

/** Why the list can't be published as it stands, or undefined. */
export const draftProblem = (items: DraftItem[]) =>
  !items.some((i) => i.isActive)
    ? 'Switch on at least one item, or add one. A list with nothing to choose can’t be published.'
    : items.length > picklistLimits.items
      ? `The list can have at most ${picklistLimits.items} items.`
      : undefined;

const most = 8;
/** Labels in a row, a long list cut short and counted. */
const named = (labels: string[]) =>
  labels.length <= most ? labels.join(', ') : `${labels.slice(0, most).join(', ')} and ${labels.length - most} more`;

/** What a publish changes in one agency's list, a sentence for each kind; none where nothing changes. */
export function effectChanges(e: RegionPicklistEffect): string[] {
  const lines: string[] = [];
  if (e.added.length) lines.push(`Gets ${named(e.added)}.`);
  if (e.changed.length) lines.push(`Changes to match: ${named(e.changed)}.`);
  if (e.switchedOff.length) lines.push(`Stops offering ${named(e.switchedOff)}.`);
  if (e.ownStops.length) lines.push(`Its own wording or choice is put aside for ${named(e.ownStops)}.`);
  if (e.ownItemsStop)
    lines.push(
      `${counted(e.ownItemsStop, 'One item the region’s list does not have is', 'items the region’s list does not have are')} switched off.`,
    );
  if (e.ownResumes)
    lines.push(
      counted(e.ownResumes, 'One item goes back to how it was', 'items go back to how they were') + ' before the lock.',
    );
  return lines;
}

/** What stays the agency's own, which a region's list never overrides unless it is locked. */
export function effectKeeps(e: RegionPicklistEffect): string[] {
  const lines: string[] = [];
  if (e.keepsOwnLabel.length) lines.push(`Keeps its own label for ${named(e.keepsOwnLabel)}.`);
  if (e.stillOffered.length) lines.push(`Still offers ${named(e.stillOffered)}, which the region has switched off.`);
  if (e.keptOff.length) lines.push(`Has switched off ${named(e.keptOff)} itself.`);
  if (e.ownItems) {
    // Items are matched by code alone, and the region is not shown an agency's own: the count is what prompts the call.
    const twice = ' If one of them is a new item under another code, it offers both: ask before you publish.';
    lines.push(
      `Keeps ${counted(e.ownItems, 'one item', 'items')} the region’s list does not have.${e.added.length ? twice : ''}`,
    );
  }
  if (e.notForItsState.length) lines.push(`Isn’t given ${named(e.notForItsState)}: for agencies of another state.`);
  return lines;
}

export const agenciesWithout = (agencies: RegionPicklistAgency[]) => agencies.filter((a) => !a.effect.hasList);

/** The notice after a publish or a withdrawal. */
export function publishedNotice(name: string, copiedTo: string[], notCopiedTo: string[], withdrawn: boolean) {
  const done = withdrawn ? `The region no longer publishes ${name}.` : `${name} is published.`;
  const changed =
    copiedTo.length === 0
      ? ' No agency’s list needed a change.'
      : ` ${counted(copiedTo.length, 'One agency’s list', 'agencies’ lists')} changed.`;
  return notCopiedTo.length ? done : done + changed;
}
