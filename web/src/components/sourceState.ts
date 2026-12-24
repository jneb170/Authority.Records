// Where a read a screen is composed from stands, for what must not mix up "none" with "not known" (roadmap 4.13): the
// record header (RecordSummary) and the parts that fold (EmptyParts).
import type { UseQueryResult } from '@tanstack/react-query';

/**
 * A read: `notAllowed` (the user's role may not ask), `notRead` (not asked: the record is deleted), `loading`, `failed`
 * (no answer, and none from before), or `read`. Only `read` carries data, so nothing else can be taken for empty.
 */
export type Source<T> =
  { status: 'notAllowed' } | { status: 'notRead' } | { status: 'loading' } | { status: 'failed' } | Read<T>;
export interface Read<T> {
  status: 'read';
  data: T;
}

/** The state of a query, `allowed` being whether the user's role may ask for it. A failed refresh keeps the last answer. */
export function sourceOf<T>(
  query: Pick<UseQueryResult<T>, 'data' | 'isError' | 'fetchStatus'>,
  allowed = true,
): Source<T> {
  if (!allowed) return { status: 'notAllowed' };
  if (query.data !== undefined) return { status: 'read', data: query.data };
  if (query.isError) return { status: 'failed' };
  return { status: query.fetchStatus === 'idle' ? 'notRead' : 'loading' };
}
