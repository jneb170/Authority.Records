// The review queue over /api/v1/suggestions (Modules.Records.UI/Api/SuggestionApiEndpoints.cs, roadmap 1G.0 PRs 5b and 8):
// what other systems' messages suggest for the agency's reports, and a person's answer to each. Opening one is an audited
// read of the call and of the reports beside it, so it is read when it is opened and never again by itself.
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import { incomingKeys } from '../../api/incoming';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type SuggestionItem = components['schemas']['SuggestionListItemDto'];
export type SuggestionPage = components['schemas']['SuggestionPageDto'];
export type Suggestion = components['schemas']['SuggestionDto'];
export type SuggestedReport = components['schemas']['SuggestedReportDto'];
export type SuggestedPlace = components['schemas']['SuggestedPlaceDto'];
export type SuggestionKind = components['schemas']['InterfaceSuggestionKind'];
export type SuggestionStatus = components['schemas']['InterfaceSuggestionStatus'];
export type Rejection = NonNullable<components['schemas']['InterfaceSuggestionRejection']>;
export type Refusal = NonNullable<components['schemas']['InterfaceSuggestionRefusal']>;
export type NoDraft = NonNullable<components['schemas']['InterfaceNoDraftReason']>;
export type AcceptRequest = components['schemas']['AcceptSuggestionRequest'];
export type AcceptValues = components['schemas']['AcceptSuggestionValues'];
export type Accepted = components['schemas']['AcceptedSuggestionDto'];
export type RecordSource = components['schemas']['RecordSourceDto'];

/** The queue's views, in their tabs' order (SuggestionQueueView). */
export const views = ['Open', 'Accepted', 'Rejected', 'Undone', 'Settled'] as const;
export type View = (typeof views)[number];

export interface QueueParams {
  view: View;
  kind?: SuggestionKind | undefined;
  page: number;
  size: number;
}

/** A screenful to work through, not a long list. */
export const queuePageSize = 25;

export const queueQuery = (params: QueueParams) =>
  queryOptions({
    queryKey: [...incomingKeys.lists, params] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/suggestions', {
          signal,
          params: {
            query: {
              view: params.view,
              ...(params.kind && { kind: params.kind }),
              page: params.page,
              pageSize: params.size,
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

export const suggestionQuery = (id: string) =>
  queryOptions({
    queryKey: incomingKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/suggestions/{id}', { signal, params: { path: { id } } })),
    // What it is compared with is found as it is opened, so an earlier look is never shown again.
    gcTime: 0,
    staleTime: Infinity,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  });

export const acceptSuggestion = (id: string, body: AcceptRequest) =>
  unwrap(() => api.POST('/api/v1/suggestions/{id}/accept', { params: { path: { id } }, body }));

export const rejectSuggestion = (id: string, revision: number, reason: Rejection) =>
  unwrap(() => api.POST('/api/v1/suggestions/{id}/reject', { params: { path: { id } }, body: { revision, reason } }));

export const undoSuggestion = (id: string) =>
  unwrap(() => api.POST('/api/v1/suggestions/{id}/undo', { params: { path: { id } } }));

/** Which systems' messages a report, and changes to it, came from (incident.read). */
export const incidentSourcesQuery = (incidentId: string) =>
  queryOptions({
    queryKey: ['incoming', 'sources', incidentId] as const,
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/sources', { signal, params: { path: { id: incidentId } } })),
  });

/** After an answer or an undo: the queue and its count, and the reports and calls it touched, read again where shown. */
export const queueChanged = (queryClient: QueryClient) =>
  Promise.all(
    [incomingKeys.lists, incomingKeys.counts, ['incoming', 'sources'], ['incidents'], ['calls']].map((queryKey) =>
      queryClient.invalidateQueries({ queryKey }),
    ),
  );
