// What the merge screen decides before it sends (classic retirement B9, as the Blazor NameMerge page decided it): which
// record survives, which value it keeps of each field the two hold differently, and the words for what is linked to each
// and for what the merge did. The server checks the fields it is sent (NameMergeFields) and keeps the rest of the
// survivor's values; nothing here is a rule the server relies on.
import type { MergeField, MergePreview, MergeResult, MergeSide } from './duplicatesApi';

export type SideKey = 'first' | 'second';

/** The reviewer's own choices, by field key: a field not in it has the default for the survivor chosen. */
export type FieldPicks = Readonly<Record<string, SideKey>>;

export const otherSide = (side: SideKey): SideKey => (side === 'first' ? 'second' : 'first');

/** The older record survives unless the reviewer chooses: its number is the one on the most paperwork. */
export const defaultSurvivor = (preview: Pick<MergePreview, 'first' | 'second'>): SideKey =>
  preview.first.recordNumber <= preview.second.recordNumber ? 'first' : 'second';

/** The survivor keeps its own value, except where it has none and the other record has one. */
export function defaultPick(field: MergeField, survivor: SideKey): SideKey {
  const survivorEmpty = survivor === 'first' ? field.firstIsEmpty : field.secondIsEmpty;
  const otherEmpty = survivor === 'first' ? field.secondIsEmpty : field.firstIsEmpty;
  return survivorEmpty && !otherEmpty ? otherSide(survivor) : survivor;
}

/** The value the survivor keeps for the field: the reviewer's choice, or the default. */
export const pickOf = (field: MergeField, survivor: SideKey, picks: FieldPicks): SideKey =>
  picks[field.key] ?? defaultPick(field, survivor);

/** The fields whose retired record's value the survivor takes: the request's `fieldsFromRetired`. */
export const fieldsFromRetired = (fields: readonly MergeField[], survivor: SideKey, picks: FieldPicks): string[] =>
  fields.filter((f) => pickOf(f, survivor, picks) !== survivor).map((f) => f.key);

export const sideOf = (preview: Pick<MergePreview, 'first' | 'second'>, side: SideKey): MergeSide =>
  side === 'first' ? preview.first : preview.second;

function count(n: number, one: string, many = `${one}s`): string {
  return `${n} ${n === 1 ? one : many}`;
}

/**
 * "2 arrests, 0 citations, …": what is linked to the name in the reviewer's agency, of the record types they can read.
 * A count the server withheld (null: the reviewer cannot read that type) is left out, never shown as 0 (roadmap 1.3).
 * Empty when they can read none of them.
 */
export function linkedCounts(side: MergeSide): string {
  const counts: [number | null | undefined, string, string?][] = [
    [side.arrests, 'arrest'],
    [side.citations, 'citation'],
    [side.filings, 'filing'],
    [side.involvements, 'report involvement'],
    [side.nibrsSegments, 'NIBRS victim or offender', 'NIBRS victims and offenders'],
    [side.protectionOrders, 'protection order'],
    [side.warrants, 'warrant'],
    [side.fieldContacts, 'field contact'],
    [side.evidenceReturns, 'evidence return'],
  ];
  return counts
    .filter((c): c is [number, string, string?] => typeof c[0] === 'number')
    .map(([n, one, many]) => count(n, one, many))
    .join(', ');
}

/**
 * "1 photo, 4 detail rows, 2 files of your agency’s": on the name itself, whoever reads it. The files are the reviewer's
 * agency's, less any the name's own list leaves out for them (roadmap 1.8, D35), so a 0 is never said: it could be untrue.
 */
export const ownCounts = (side: MergeSide): string =>
  [
    count(side.photos, 'photo'),
    count(side.detailRows, 'detail row'),
    ...(side.attachments > 0 ? [count(side.attachments, 'file of your agency’s', 'files of your agency’s')] : []),
  ].join(', ');

/** What the merge did, as the Blazor page said it. Its counts are of what the reviewer may see (roadmap 1.3, D35). */
export function mergeResultText(result: MergeResult): string {
  const retired = `No. ${result.retiredRecordNumber}`;
  return (
    `${retired} is now kept read only and leads to No. ${result.survivorRecordNumber}. ` +
    `${count(result.reportLinksMoved, 'report link')}, ${count(result.detailRowsMoved, 'detail row')} and ` +
    `${count(result.photosMoved, 'photo')} moved; ` +
    `${count(result.fieldsTaken, 'field was', 'fields were')} taken from ${retired}.`
  );
}

/** The report links left on the retired name because the same report already lists the survivor in that role. */
export function involvementsLeftText(result: MergeResult): string | undefined {
  if (result.involvementsLeft <= 0) return undefined;
  return (
    `${count(result.involvementsLeft, 'report link stays', 'report links stay')} on No. ${result.retiredRecordNumber} ` +
    `because the same report already lists No. ${result.survivorRecordNumber} in that role.`
  );
}

/**
 * The organization contact rows left naming the retired name (roadmap 1.13): the organization already lists the survivor in
 * that role, or is the survivor. Counted only for organizations the reviewer may see.
 */
export function contactsLeftText(result: MergeResult): string | undefined {
  if (result.contactsLeft <= 0) return undefined;
  const survivor = `No. ${result.survivorRecordNumber}`;
  const one = result.contactsLeft === 1;
  return (
    `${count(result.contactsLeft, 'organization contact stays', 'organization contacts stay')} naming No. ${result.retiredRecordNumber}, ` +
    `because ${one ? 'its organization already lists' : 'their organizations already list'} ${survivor} in that role ` +
    `or ${one ? 'is' : 'are'} ${survivor} itself.`
  );
}

/** A whole record number, 1 or more, as typed (spaces around it ignored); undefined for anything else. */
export function recordNumberOf(text: string): number | undefined {
  const trimmed = text.trim();
  if (!/^\d{1,15}$/.test(trimmed)) return undefined;
  const n = Number(trimmed);
  return n >= 1 ? n : undefined;
}
