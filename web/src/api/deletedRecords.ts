// Gating the sub-reads of a record that a deleted record does not have (an incident's readiness and review, an arrest's
// related lists...): their routes answer 404 once the record is deleted.
import type { QueryClient, QueryKey } from '@tanstack/react-query';

/**
 * `enabled` for such a read, evaluated when a fetch is decided, from the record cached under `detailKey`. A delete
 * marks the record deleted in the cache at once (`setQueryData`), and an invalidation in the same tick (the lock's
 * release on leaving edit mode) then skips these reads, where an `enabled` from the last render would still let them
 * through. Pass the record's detail key: `unlessDeleted(queryClient, incidentKeys.detail(id))`.
 */
export const unlessDeleted = (queryClient: QueryClient, detailKey: QueryKey) => () =>
  !queryClient.getQueryData<{ isDeleted?: boolean | null }>(detailKey)?.isDeleted;
