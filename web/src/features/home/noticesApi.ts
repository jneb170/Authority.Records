// The signed-in user's notifications (roadmap 4.4), GET/DELETE /api/v1/me/notices: what others did to their work. The server keeps
// which record and what happened, and reads the record's number through the rules its own page uses, every time: a notice about a
// record the user may no longer see is simply not in the answer, so nothing here explains an absence.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Notice = components['schemas']['WorkNoticeDto'];
export type Notices = components['schemas']['MyNoticesDto'];

/** Every read of the list is under this key. */
const noticesKey = ['me', 'notices'] as const;

/** The latest few, or all of them. Asked when home is shown and when the user comes back to it, never on a timer: each read is an audit row. */
export const noticesQuery = (take?: number) =>
  queryOptions({
    queryKey: [...noticesKey, take ?? 'all'] as const,
    refetchOnMount: 'always',
    staleTime: 60_000,
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/me/notices', { signal, params: { query: take ? { take } : {} } })),
  });

/** Clears one as it was read: if something newer has happened since, that stays on the list. */
export const clearNotice = (notice: Notice) =>
  unwrap(() =>
    api.DELETE('/api/v1/me/notices/{id}', {
      params: { path: { id: notice.id }, query: { upTo: notice.happenedAtUtc } },
    }),
  );

/** Clears all up to the newest one the user has in front of them. */
export const clearNotices = (newest: Notice) =>
  unwrap(() => api.DELETE('/api/v1/me/notices', { params: { query: { upTo: newest.happenedAtUtc } } }));

export const withoutNotice = (data: Notices, cleared: Notice): Notices => {
  const items = data.items.filter((n) => n.id !== cleared.id);
  return { ...data, items, totalCount: data.totalCount - (data.items.length - items.length) };
};

/**
 * Takes a notice off what this page holds, before the server has answered. An answer that set out earlier would bring it back,
 * so it is not waited for.
 */
export async function forgetNotice(queryClient: QueryClient, cleared: Notice) {
  await queryClient.cancelQueries({ queryKey: noticesKey });
  queryClient.setQueriesData<Notices>({ queryKey: noticesKey }, (data) => data && withoutNotice(data, cleared));
}

/** Puts back one that the server did not clear, at its place, for what is held now can be all there is to see until the next read. */
export const restoreNotice = (queryClient: QueryClient, kept: Notice) =>
  queryClient.setQueriesData<Notices>({ queryKey: noticesKey }, (data) =>
    !data || data.items.some((n) => n.id === kept.id)
      ? data
      : {
          ...data,
          items: [...data.items, kept].sort((a, b) => b.happenedAtUtc.localeCompare(a.happenedAtUtc)),
          totalCount: data.totalCount + 1,
        },
  );

/** Asks the list on the screen again: one that was cut has another to show, and a refusal means it is not as it was. */
export const askNoticesAgain = (queryClient: QueryClient) => queryClient.invalidateQueries({ queryKey: noticesKey });
