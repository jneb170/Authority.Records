// What a person chose for a record list (roadmap 3.11 PR 9b), read from their own settings (GET /me/settings), and the filter the
// list starts with. A list opened with no filter gets theirs in its address, in place of the bare one, so what is shown can
// still be bookmarked, shared and restored with Back. `everything` in the address says they took it off, which a reload, a
// sort and Back keep. A preference never keeps a list from opening: where it can't be read, the list is the standard one.
import type { QueryClient } from '@tanstack/react-query';
import { useQuery } from '@tanstack/react-query';
import { redirect, type ParsedLocation } from '@tanstack/react-router';
import { useMemo } from 'react';
import { z } from 'zod';
import { mySettingsQuery, mySettingValue, type MySettings } from '../api/mySettings';
import { recordList, type ListFilter, type RecordListId } from './recordLists';

/** The address's mark that the person took their starting filter off; part of the schema of each list that has one. */
export const everythingParam = { everything: z.literal(true).optional().catch(undefined) };
export interface Everything {
  everything?: true | undefined;
}

/** The columns the person left out of the list. An id the list does not know is none of its columns. */
export function hiddenColumns(mine: MySettings | undefined, id: RecordListId): ReadonlySet<string> {
  const list = recordList(id);
  const stored = (mine && mySettingValue(mine, list.columnsKey))?.split(',') ?? [];
  return new Set(list.columns.map((c) => c.id).filter((c) => stored.includes(c)));
}

/** The filter the person starts the list with; undefined for the list's own start. */
export function startingFilter(mine: MySettings | undefined, id: RecordListId) {
  const { filterKey, filters } = recordList(id);
  const stored = mine && filterKey ? mySettingValue(mine, filterKey) : null;
  const chosen = filters?.find((f) => f.id === stored);
  return chosen?.search ? (chosen as ListFilter & Required<Pick<ListFilter, 'search'>>) : undefined;
}

/** What an address may hold without filtering the list. */
const notFilters = new Set(['sort', 'desc', 'page', 'size', 'everything']);

const isSet = (value: unknown) => value !== undefined && value !== null && value !== '';

/** Whether the list was opened with a filter of its own, or something typed (kept in the history entry, not the address). */
function isFiltered({ search, state }: Pick<ParsedLocation, 'search' | 'state'>, id: RecordListId) {
  return (
    Object.entries(search).some(([key, value]) => !notFilters.has(key) && isSet(value)) ||
    Object.values(state.typedSearch?.[id] ?? {}).some(isSet) ||
    (id === 'citations' && isSet(state.citationDescription))
  );
}

/**
 * A list route's `beforeLoad`, after its permission check: the person's settings are read before the list shows, so no column comes
 * and goes, and a list opened with no filter goes on to the one they start with. The read is not tried again, as at the
 * start of a session (`startBeforeLoad`, layout/startingScreen.ts).
 */
export async function openList(
  queryClient: QueryClient,
  location: Pick<ParsedLocation, 'pathname' | 'search' | 'state'>,
  id: RecordListId,
): Promise<void> {
  const mine = await queryClient.ensureQueryData({ ...mySettingsQuery, retry: false }).catch(() => undefined);
  const start = startingFilter(mine, id);
  if (!start || (location.search as Everything).everything || isFiltered(location, id)) return;
  // What another page left for the list ("Citation #12 deleted") goes with it; the router's own keys are the new entry's.
  const state = Object.fromEntries(
    Object.entries(location.state).filter(([key]) => key !== 'key' && !key.startsWith('__')),
  );
  throw redirect({
    to: location.pathname as never,
    // Another page of the list as it was unfiltered is no page of this one.
    search: { ...location.search, page: undefined, ...start.search } as never,
    state: state as never,
    replace: true,
  });
}

/** What the signed-in person chose for the list. */
export function useRecordList(id: RecordListId) {
  const { data: mine } = useQuery(mySettingsQuery);
  const hidden = useMemo(() => hiddenColumns(mine, id), [mine, id]);
  const start = startingFilter(mine, id);
  return {
    hidden,
    /** The mark for the address of a search, `filtered` or not: without it a cleared list would start over with their filter. */
    everything: (filtered: boolean): true | undefined => (start && !filtered ? true : undefined),
  };
}

/** Whether the list shows its starting filter now, whatever was added to it. */
export const showsStart = (start: ListFilter | undefined, params: object) =>
  start?.search !== undefined &&
  Object.entries(start.search).every(([key, value]) => (params as Record<string, unknown>)[key] === value);
