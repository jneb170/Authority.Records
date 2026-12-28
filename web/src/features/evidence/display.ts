// How an evidence item's place and people read on the screens. The server sends ids, names as they were recorded, a
// location's path and an outside party's code; a party's name comes from the agency's picklist (`partyLabel`).
import type { Endpoint, EvidenceItem, EvidenceListItem, EvidenceLocation, PicklistItem, TagOnlyItem } from './api';
import { statusLabels } from './labels';

export type PartyLabel = (code: string) => string;

/** A picklist code's label, or the code itself while the list is not read (or the code is no longer in it). */
export const codeLabel = (items: PicklistItem[] | undefined) => (code: string) =>
  items?.find((i) => i.value === code)?.label ?? code;

/** A person as an act recorded them: the name, with the number they carried when there is one. */
export const personText = (name: string | null | undefined, number?: string | null) =>
  name ? (number ? `${name} (${number})` : name) : 'A user with no name set';

/** Where an act took the item from, or to: a location's path, an agency user, or an outside party and its person. */
export function endpointText(endpoint: Endpoint | null | undefined, partyLabel: PartyLabel): string | undefined {
  if (!endpoint) return undefined;
  if (endpoint.locationId) return endpoint.locationPath ?? 'A storage location';
  if (endpoint.userId) return personText(endpoint.userName, endpoint.userNumber);
  if (endpoint.partyCode)
    return endpoint.partyPersonName
      ? `${partyLabel(endpoint.partyCode)}, ${personText(endpoint.partyPersonName, endpoint.partyPersonNumber)}`
      : partyLabel(endpoint.partyCode);
  return undefined;
}

type Placed = Pick<
  EvidenceListItem,
  | 'tagOnly'
  | 'status'
  | 'disposedKind'
  | 'locationPath'
  | 'holderUserId'
  | 'holderUserName'
  | 'holderPartyCode'
  | 'pendingReceiverUserId'
  | 'pendingMissingEventId'
>;

/** Where an item told by its tag alone is: its shelf, or that it is on none, never why. */
export const tagOnlyWhere = (item: { locationPath: string | null }) => item.locationPath ?? 'Not on a shelf';

/**
 * Where the item is now, in a few words: a location's path, who has it, or what it waits for; and that it was reported missing,
 * while that waits for a second person. The list's CSV says the same (ExportEvidenceList.cs).
 */
export function whereText(
  item: Placed | Pick<TagOnlyItem, 'tagOnly' | 'locationPath'>,
  partyLabel: PartyLabel,
  meId?: string,
): string {
  if (item.tagOnly) return tagOnlyWhere(item);
  const where = placeText(item, partyLabel, meId);
  return item.pendingMissingEventId ? `${where}; reported missing, not confirmed yet` : where;
}

function placeText(item: Placed, partyLabel: PartyLabel, meId?: string): string {
  const isMe = Boolean(meId) && item.holderUserId === meId;
  const holder = isMe ? 'you' : personText(item.holderUserName);
  switch (item.status) {
    case 'Submitted':
      if (item.locationPath) return `${item.locationPath}, waiting to be accepted`;
      if (item.pendingReceiverUserId)
        return item.pendingReceiverUserId === meId ? 'Handed to you to accept' : 'Handed to a custodian to accept';
      return item.holderUserId ? `Sent back to ${holder}` : 'Submitted';
    case 'InStorage':
      // A destruction its witness has not confirmed: the agency still answers for the item, but nobody should look for it on its shelf.
      if (item.disposedKind)
        return `Recorded as destroyed from ${item.locationPath ?? 'storage'}, not confirmed by the witness yet`;
      return item.locationPath ?? 'In storage';
    case 'InTransit':
      return item.pendingReceiverUserId === meId && meId
        ? `On its way to you from ${holder}`
        : `On its way from ${holder}`;
    case 'CheckedOut':
      return item.holderPartyCode ? `Out to ${partyLabel(item.holderPartyCode)}` : `Checked out to ${holder}`;
    case 'Missing':
      return 'Missing';
    case 'Disposed':
      return 'Disposed of';
    default:
      return statusLabels[item.status as keyof typeof statusLabels] ?? String(item.status);
  }
}

/** The values recorded for an item: the count, packaging, seal, a counted amount and a gross weight, where recorded. */
export function valuesText(
  values: Pick<
    EvidenceItem,
    'quantity' | 'packagingCode' | 'sealNumber' | 'currencyAmount' | 'grossWeight' | 'weightUnit'
  >,
  packagingLabel: (code: string) => string,
): string {
  const parts = [`${values.quantity.toLocaleString('en-US')} ${values.quantity === 1 ? 'piece' : 'pieces'}`];
  if (values.packagingCode) parts.push(packagingLabel(values.packagingCode));
  if (values.sealNumber) parts.push(`seal ${values.sealNumber}`);
  if (values.currencyAmount != null)
    parts.push(values.currencyAmount.toLocaleString('en-US', { style: 'currency', currency: 'USD' }) + ' counted');
  if (values.grossWeight != null) parts.push(`${values.grossWeight} ${values.weightUnit ?? ''} gross`.trim());
  return parts.join(', ');
}

const monthDay = new Intl.DateTimeFormat('en-US', { timeZone: 'UTC', year: 'numeric', month: 'short', day: 'numeric' });

/** A calendar date the server sends as "2026-12-19", as "Dec 19, 2026": a date, so no time zone moves it. */
export function formatDate(date: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date);
  return m ? monthDay.format(Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3]))) : date;
}

/** Whether a checkout or hand-off is past its due date: the day after it is due, on the agency's calendar (`today`). */
export const isOverdue = (dueOn: string | null | undefined, status: string, today: string) =>
  Boolean(dueOn) && (status === 'CheckedOut' || status === 'InTransit') && (dueOn as string) < today;

/** A storage location as a choice reads it: its path from the top, as the chain names it, and its code. */
export function locationLabel(location: EvidenceLocation, all: readonly EvidenceLocation[]): string {
  const names = [location.name];
  const seen = new Set([location.id]);
  let parent = all.find((l) => l.id === location.parentId);
  while (parent && !seen.has(parent.id)) {
    names.unshift(parent.name);
    seen.add(parent.id);
    parent = all.find((l) => l.id === parent?.parentId);
  }
  return `${names.join(' / ')} (${location.code})`;
}

/**
 * The storage location a scanned label (LOC: and its code) names, or why it cannot take an item: a code the agency has not
 * got, a drop locker (a place to submit into, not to store), or a location no longer in use. The server refuses the same.
 */
export function storageLocationByCode(
  locations: readonly EvidenceLocation[],
  code: string,
): { location: EvidenceLocation; problem?: undefined } | { location?: undefined; problem: string } {
  const found = locations.find((l) => l.code === code);
  if (!found) return { problem: `No location of your agency has the code ${code}.` };
  if (found.isTemporary) return { problem: `${code} is a drop locker, not a storage location.` };
  if (!found.isActive) return { problem: `${code} is no longer in use.` };
  return { location: found };
}
