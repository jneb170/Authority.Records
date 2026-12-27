// Recently opened records (roadmap 5.1): the signed-in user's own list, GET/PUT/DELETE /api/v1/me/recent. The server keeps only
// which record and when, and reads each one through the rules its own page uses, every time: a record the user may no longer
// see is simply not in the answer, so nothing here ever explains an absence.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import type { PinRecordType } from '../pins/api';

export type RecentRecord = components['schemas']['RecentRecordItemDto'];
export type RecentRecords = components['schemas']['MyRecentRecordsDto'];
/** What the user did with the record: opened its page, or put it into a form. */
export type RecentAct = components['schemas']['RecentRecordAct'];

/** Every read of the list is under this key. */
export const recentKey = ['me', 'recent'] as const;

/** How long a read of the list is shown before it is asked again. Each read is an audit row that names what it showed. */
export const recentFreshMs = 60_000;

/** The whole list with the pinned records, for the panel. Read when the panel opens, never while it is shut. */
export const recentPanelQuery = queryOptions({
  queryKey: [...recentKey, 'panel'] as const,
  staleTime: recentFreshMs,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/recent', { signal, params: { query: { pinned: true } } })),
});

/** The latest few, for a screen that shows no more than these. */
export const latestRecentQuery = (take: number) =>
  queryOptions({
    queryKey: [...recentKey, 'latest', take] as const,
    staleTime: recentFreshMs,
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/recent', { signal, params: { query: { take } } })),
  });

export const removeRecent = (recordType: string, recordId: string) =>
  unwrap(() => api.DELETE('/api/v1/me/recent/{recordType}/{recordId}', { params: { path: { recordType, recordId } } }));

export const clearRecent = () => unwrap(() => api.DELETE('/api/v1/me/recent'));

/** What the panel shows without a record that was taken off, or with the list cleared; the pinned records stay on it. */
export const withoutRecent = (data: RecentRecords, taken?: RecentRecord): RecentRecords =>
  taken
    ? { ...data, items: data.items.filter((item) => !sameRecord(taken)(item)) }
    : { ...data, items: [], pinnedItems: data.pinnedItems.map((item) => ({ ...item, lastAtUtc: null })) };

/**
 * After the server took a record off the list, or cleared it: every list this page still holds forgets it too, Ctrl K's
 * among them, so that nothing shows it again from memory while the server is asked, or without asking.
 */
export async function forgetRecent(queryClient: QueryClient, taken?: RecentRecord) {
  const panel = { queryKey: recentPanelQuery.queryKey };
  // An answer that set out before the server had done it would bring the record back: it is asked for again.
  const asking = queryClient.isFetching(panel) > 0;
  await queryClient.cancelQueries({ queryKey: recentKey });
  queryClient.setQueryData(panel.queryKey, (data) => data && withoutRecent(data, taken));
  await Promise.all([
    asking && queryClient.invalidateQueries(panel),
    queryClient.resetQueries({ queryKey: [...recentKey, 'latest'] }),
  ]);
}

export const sameRecord = (a: Pick<RecentRecord, 'recordType' | 'recordId'>) => (b: typeof a) =>
  a.recordType === b.recordType && a.recordId === b.recordId;

/**
 * Tells the server that the user opened a record or put it into a form, and brings the lists on the screen up to date. An
 * open panel that already has the record moves it to the top by itself; it asks the server again only for a record it does
 * not know, or when what it shows is a minute old. A failure is nobody's to act on: the record is just not on the list.
 */
export async function noteRecent(
  queryClient: QueryClient,
  recordType: PinRecordType,
  recordId: string,
  act: RecentAct,
) {
  try {
    await unwrap(() =>
      api.PUT('/api/v1/me/recent/{recordType}/{recordId}', {
        params: { path: { recordType, recordId } },
        body: { act },
      }),
    );
  } catch {
    return;
  }
  const panel = queryClient.getQueryState(recentPanelQuery.queryKey);
  const known = panel?.data?.items.find(sameRecord({ recordType, recordId }));
  if (panel?.data && known && !panel.isInvalidated && Date.now() - panel.dataUpdatedAt < recentFreshMs) {
    const lastAtUtc = new Date().toISOString();
    const noted = (item: RecentRecord) => (sameRecord(known)(item) ? { ...item, lastAtUtc } : item);
    queryClient.setQueryData(
      recentPanelQuery.queryKey,
      {
        ...panel.data,
        items: [noted(known), ...panel.data.items.filter((item) => item !== known)],
        pinnedItems: panel.data.pinnedItems.map(noted),
      },
      // As old as it was: moving a row is not a fresh answer of the server.
      { updatedAt: panel.dataUpdatedAt },
    );
  } else await queryClient.invalidateQueries({ queryKey: recentPanelQuery.queryKey });
  await queryClient.invalidateQueries({ queryKey: [...recentKey, 'latest'] });
}
