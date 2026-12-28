// What an officer starts a report from (roadmap 4.13, entry by type, E7): the agency's types that are on, in its order, with
// what each one puts on the report (`GET /api/v1/entry-types/for-entry`, incident.write). The administrator's read of the
// whole list belongs to the Entry types screen; both keys start alike, so a change made there is read again here.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import type { components } from '../../../api/schema.gen';

export type EntryChoices = components['schemas']['EntryTypeChoicesDto'];
export type EntryChoice = components['schemas']['EntryTypeChoiceDto'];

export const entryChoicesQuery = queryOptions({
  queryKey: ['entry-types', 'for-entry'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/entry-types/for-entry', { signal })),
});

/**
 * The one save of a new report (`POST /api/v1/incidents/start`, E19): 201 with the report, or 200 with `alreadyStarted`
 * for a request that was saved before. Sent again with the same start key it saves nothing twice (E22).
 */
export const sendStartReport = (body: components['schemas']['StartReportRequest']) =>
  unwrap(() => api.POST('/api/v1/incidents/start', { body }));

/** The second request of "Save and submit" (E23): the submit for review that exists. */
export const submitForReview = (id: string) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/review/submit', { params: { path: { id } }, body: { approveNow: false } }),
  );
