// A name's merges and the records that point at it, over /api/v1 (Modules.Records.UI/Api/NameIndexApiEndpoints.cs,
// 1.25 PR 12c): the merge history and undoing a merge, the linked records and moving one to another name (classic
// retirement B8c; the Blazor NameMergeHistory and NameLinksPanel). The server decides: undoing and moving need
// name.merge, the links too, and a move of a protection order's party protection-order.write as well.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import { ApiProblem } from '../../../api/problems';
import type { components } from '../../../api/schema.gen';

export type NameMerge = components['schemas']['NameMergeSummaryDto'];
export type NameLink = components['schemas']['NameLinkDto'];
export type UnmergeResult = components['schemas']['UnmergeNameResult'];

export const nameMergesKey = (nameId: string) => ['names', 'merges', nameId] as const;
export const nameLinksKey = (nameId: string) => ['names', 'links', nameId] as const;

/** The merges the name took part in, as survivor or as the retired record, newest first (name.read). */
export const nameMergesQuery = (nameId: string) =>
  queryOptions({
    queryKey: nameMergesKey(nameId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/names/{id}/merges', { signal, params: { path: { id: nameId } } })),
  });

/** The user's agency's records that point at the name, of the types they may read (name.merge). */
export const nameLinksQuery = (nameId: string) =>
  queryOptions({
    queryKey: nameLinksKey(nameId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/names/{id}/links', { signal, params: { path: { id: nameId } } })),
  });

/** Undoes a merge, with the reason the reviewer typed (kept with the merge). */
export const unmergeName = (mergeId: string, reason: string) =>
  unwrap(() => api.POST('/api/v1/name-merges/{mergeId}/unmerge', { params: { path: { mergeId } }, body: { reason } }));

/** Moves one record from this name to another, with the reason; the record's snapshot of the person is kept. */
export const relinkNameRecord = (
  link: Pick<NameLink, 'recordType' | 'recordId'>,
  fromNameId: string,
  toNameId: string,
  reason: string,
) =>
  unwrap(() =>
    api.POST('/api/v1/names/relink', {
      body: { recordType: link.recordType, recordId: link.recordId, fromNameId, toNameId, reason },
    }),
  );

/** A merge's, an undo's and a move's reason limit (NameMerge.ReasonMaxLength). */
export const reasonMaxLength = 500;

/** The id a withheld link carries (a victim's pseudonym, roadmap 1.27): it names no record and cannot be moved. */
export const emptyId = '00000000-0000-0000-0000-000000000000';

/** "Merge undone. No. 10002 is back in the index; …": what the undo did, as the Blazor history said it. */
export function unmergeText(result: UnmergeResult): string {
  const restored =
    result.fieldsRestored > 0
      ? ` and ${count(result.fieldsRestored, 'field')} of No. ${result.survivorRecordNumber} ${result.fieldsRestored === 1 ? 'was' : 'were'} put back`
      : '';
  const kept = result.fieldsKept + result.itemsKept;
  return (
    `Merge undone. No. ${result.restoredRecordNumber} is back in the index; ` +
    `${count(result.itemsMovedBack, 'link or detail row', 'links and detail rows')} went back to it${restored}.` +
    (kept > 0
      ? ` ${count(kept, 'item')} changed or moved since the merge ${kept === 1 ? 'was' : 'were'} left as ${kept === 1 ? 'it is' : 'they are'}.`
      : '')
  );
}

function count(n: number, one: string, many = `${one}s`): string {
  return `${n} ${n === 1 ? one : many}`;
}

/** The move's refusals of the name chosen (RelinkNameRecordHandler, NameLinkRules): said on the name's field. */
const targetCodes = new Set(['name.link.target', 'name.link.same', 'name.link.duplicate', 'name.link.person']);

/**
 * The server's messages for a refused undo or move that belong on the form's own fields: a 400's `errors` (the reason,
 * or the name chosen), and the move's refusals of the name chosen by their code. Undefined for any other refusal,
 * which the form shows as a problem.
 */
export function validationMessages(error: unknown): { reason?: string; target?: string; other?: string } | undefined {
  if (!(error instanceof ApiProblem)) return undefined;
  if (error.code && targetCodes.has(error.code)) return { target: error.message };
  if (!error.problem.errors) return undefined;
  const found: { reason?: string; target?: string; other?: string } = {};
  for (const [key, messages] of Object.entries(error.problem.errors)) {
    const text = messages.join(' ');
    const field = key.toLowerCase();
    if (field === 'reason') found.reason = text;
    else if (field === 'tonameid') found.target = text;
    else found.other = [found.other, text].filter(Boolean).join(' ');
  }
  return found;
}
