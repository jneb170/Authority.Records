// Dispatch's calls for service over /api/v1/calls (Modules.Records.UI/Api/CallApiEndpoints.cs, roadmap 1G.0 PRs 5a and 8).
// A call is dispatch's record: nothing here changes one. The list is always read with the POST, so a call number or an
// address never travels in a URL (#342). The caller and the remarks are a read of their own, each one recorded, so they
// are read when asked for and never again by themselves.
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import { incomingKeys } from '../../api/incoming';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import type { CreateIncidentRequest, Incident } from '../incidents/api';

export type CallListItem = components['schemas']['CallListItemDto'];
export type Call = components['schemas']['CallDto'];
export type CallReport = components['schemas']['CallReportDto'];
export type CallRemarks = components['schemas']['CallRemarksDto'];
export type ReportNeed = components['schemas']['CallReportNeed'];

/** The server's sort keys (CallSortFields). */
export const CallSort = { received: 'received', number: 'num' } as const;

export interface CallListParams {
  /** Typed: a call number, dispatch's report number, an address or a place's name. Never in the URL. */
  q?: string | undefined;
  from?: string | undefined;
  to?: string | undefined;
  mine?: boolean | undefined;
  need?: ReportNeed | undefined;
  hasReport?: boolean | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

export const callKeys = {
  all: ['calls'] as const,
  list: (params: CallListParams) => ['calls', 'list', params] as const,
  detail: (id: string) => ['calls', 'detail', id] as const,
  /** Not under `all`: reading the calls again (`callGotReport`) must not record a reading of the remarks nobody asked for. */
  remarks: (id: string) => ['call-remarks', id] as const,
  ofIncident: (incidentId: string) => ['calls', 'incident', incidentId] as const,
};

export const callListQuery = (params: CallListParams) =>
  queryOptions({
    queryKey: callKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/calls/search', {
          signal,
          body: {
            search: params.q || null,
            receivedFrom: params.from || null,
            receivedTo: params.to || null,
            mine: params.mine ?? null,
            reportNeed: params.need ?? null,
            hasReport: params.hasReport ?? null,
            sort: params.sort,
            descending: params.desc,
            page: params.page,
            pageSize: params.size,
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

/** The calls a report was started from or linked to, the first received first. */
export const callsOfIncidentQuery = (incidentId: string) =>
  queryOptions({
    queryKey: callKeys.ofIncident(incidentId),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/calls/search', { signal, body: { incidentId, sort: CallSort.received, descending: false } }),
      ),
  });

export const callQuery = (id: string) =>
  queryOptions({
    queryKey: callKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/calls/{id}', { signal, params: { path: { id } } })),
  });

/** Its caller and remarks. Dropped as soon as they are hidden: another look is another reading, recorded again. */
export const callRemarksQuery = (id: string) =>
  queryOptions({
    queryKey: callKeys.remarks(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/calls/{id}/remarks', { signal, params: { path: { id } } })),
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
  });

/**
 * Starts a report from the call (POST /calls/{id}/reports), answered as `createIncident` is: the draft read back, or only
 * its record number when it could not be. The report exists either way.
 */
export async function createIncidentFromCall(
  callId: string,
  body: CreateIncidentRequest,
): Promise<Incident | { recordNumber: number }> {
  const created: unknown = await unwrap(() =>
    api.POST('/api/v1/calls/{id}/reports', { params: { path: { id: callId } }, body }),
  );
  if (created && typeof created === 'object' && 'id' in created) return created as Incident;
  const recordNumber = (created as { recordNumber?: unknown } | undefined)?.recordNumber;
  return { recordNumber: typeof recordNumber === 'number' ? recordNumber : 0 };
}

/** Says that a report written already is of this call. A link is never taken off. */
export const linkCall = (callId: string, incidentId: string) =>
  unwrap(() => api.POST('/api/v1/calls/{id}/links', { params: { path: { id: callId } }, body: { incidentId } }));

/** After a call got a report: the calls, the queue it may have left and the reports, read again where they show. */
export const callGotReport = (queryClient: QueryClient) =>
  Promise.all([
    queryClient.invalidateQueries({ queryKey: callKeys.all }),
    queryClient.invalidateQueries({ queryKey: incomingKeys.lists }),
    queryClient.invalidateQueries({ queryKey: incomingKeys.counts }),
    queryClient.invalidateQueries({ queryKey: ['incidents'] }),
  ]);
