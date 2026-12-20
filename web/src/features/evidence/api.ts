// Evidence custody over /api/v1/evidence (Modules.Records.UI/Api/EvidenceApiEndpoints.cs, roadmap 1.11): the list, an
// item and its chain, a tag's item, what waits on the user, the people an act may name, the storage locations, and the
// writes (intake, the batch of custody acts, confirmations, notes). One query-key factory, so every write refreshes what it
// changed. A tag is a code printed on a bag, not a person's identifier, so it may travel in a URL and a query key (spec,
// "HTTP API"); the server decides who sees what (evidence.read's scope, restricted reports), and every act's rules.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import { isProblem } from '../../api/problems';
import type { components } from '../../api/schema.gen';
import type { CustodyReason, EvidenceStatus } from './labels';

export type EvidenceItem = components['schemas']['EvidenceItemDto'];
export type EvidenceListItem = components['schemas']['EvidenceItemListItemDto'];
export type EvidencePage = components['schemas']['PagedResultOfEvidenceItemListItemDto'];
export type EvidenceChain = components['schemas']['EvidenceChainDto'];
export type CustodyEvent = components['schemas']['EvidenceCustodyEventDto'];
export type Endpoint = components['schemas']['EvidenceEndpointDto'];
export type MyEvidence = components['schemas']['MyEvidenceDto'];
export type EvidencePerson = components['schemas']['EvidencePersonOptionDto'];
export type EvidenceLocation = components['schemas']['EvidenceLocationDto'];
export type TakeInRequest = components['schemas']['TakeEvidenceInRequest'];
export type TakenIn = components['schemas']['EvidenceTakenIn'];
export type CustodyEventsRequest = components['schemas']['RecordCustodyEventsRequest'];
export type BatchRecorded = components['schemas']['EvidenceBatchRecorded'];
export type ValuesInput = components['schemas']['EvidenceValuesInput'];
export type PicklistItem = components['schemas']['PicklistItemDto'];

/** The list's tabs: every item the user may see, the items they hold, and the checkouts past their due date. */
export const EvidenceTabs = ['all', 'mine', 'overdue'] as const;
export type EvidenceTab = (typeof EvidenceTabs)[number];

/** The list's filters, tab, sort and page, as they appear in the URL (routes.tsx). Codes and ids only. */
export interface EvidenceListParams {
  tab: EvidenceTab;
  status?: EvidenceStatus | undefined;
  reason?: CustodyReason | undefined;
  /** A storage location's id: that location and every one beneath it. */
  location?: string | undefined;
  /** The report an item was taken in from: Incident, Arrest or Citation, with its id. */
  ownerType?: string | undefined;
  ownerId?: string | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

/** The server's sort keys (EvidenceListSortFields). */
export const EvidenceSort = { intake: 'intake', tag: 'tag', due: 'due' } as const;

/** The agency's evidence picklists (PicklistTypes.cs): the item stores the code (`value`). */
export const EvidencePicklists = {
  category: 'EvidenceCategory',
  packaging: 'EvidencePackaging',
  party: 'EvidenceExternalParty',
  purpose: 'EvidenceCheckoutPurpose',
} as const;

/** The largest page the list takes (ListPaging.MaxPageSize). */
export const maxPageSize = 200;

export const evidenceKeys = {
  all: ['evidence'] as const,
  list: (params: EvidenceListParams) => ['evidence', 'list', params] as const,
  onReport: (ownerType: string, ownerId: string) => ['evidence', 'report', ownerType, ownerId] as const,
  detail: (id: string) => ['evidence', 'detail', id] as const,
  chain: (id: string) => ['evidence', 'detail', id, 'chain'] as const,
  byTagAll: ['evidence', 'tag'] as const,
  byTag: (tag: string) => ['evidence', 'tag', tag] as const,
  mine: ['evidence', 'mine'] as const,
  people: ['evidence', 'people'] as const,
  locations: ['evidence', 'locations'] as const,
};

export const evidenceListQuery = (params: EvidenceListParams) =>
  queryOptions({
    queryKey: evidenceKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/evidence', {
          signal,
          params: {
            query: {
              Status: params.status,
              CustodyReason: params.reason,
              LocationId: params.location,
              HeldByMe: params.tab === 'mine' ? true : undefined,
              Overdue: params.tab === 'overdue' ? true : undefined,
              OwnerType: params.ownerId ? params.ownerType : undefined,
              OwnerId: params.ownerId,
              Sort: params.sort,
              Descending: params.desc,
              Page: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

/**
 * The items taken in from one report that the user may see, for the report's Property card: one page of the largest size,
 * since a report lists far fewer items than that.
 */
export const reportEvidenceQuery = (ownerType: string, ownerId: string) =>
  queryOptions({
    queryKey: evidenceKeys.onReport(ownerType, ownerId),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/evidence', {
          signal,
          params: { query: { OwnerType: ownerType, OwnerId: ownerId, Sort: EvidenceSort.tag, PageSize: maxPageSize } },
        }),
      ),
  });

export const evidenceQuery = (id: string) =>
  queryOptions({
    queryKey: evidenceKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/evidence/{id}', { signal, params: { path: { id } } })),
  });

export const chainQuery = (id: string) =>
  queryOptions({
    queryKey: evidenceKeys.chain(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/evidence/{id}/chain', { signal, params: { path: { id } } })),
  });

/** The item with this tag, typed or scanned; a 404 when there is none the user may see. */
export const byTagQuery = (tag: string) =>
  queryOptions({
    queryKey: evidenceKeys.byTag(tag),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/evidence/by-tag/{tag}', { signal, params: { path: { tag } } })),
    retry: false,
  });

export const myEvidenceQuery = queryOptions({
  queryKey: evidenceKeys.mine,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/evidence/mine', { signal })),
});

/** The agency's others who may be named in an act (a witness, the person it goes to, a custodian). Changes rarely. */
export const peopleQuery = queryOptions({
  queryKey: evidenceKeys.people,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/evidence/people', { signal })),
  staleTime: 5 * 60_000,
});

/** The agency's active storage locations, parents before children (depth gives the level). */
export const locationsQuery = queryOptions({
  queryKey: evidenceKeys.locations,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/evidence-locations', { signal })),
  staleTime: 5 * 60_000,
});

export const takeIntoEvidence = (body: TakeInRequest) => unwrap(() => api.POST('/api/v1/evidence', { body }));

export const recordCustodyEvents = (body: CustodyEventsRequest) =>
  unwrap(() => api.POST('/api/v1/evidence/custody-events', { body }));

/** The receiver of a hand-off, or the witness an act names, confirms it: now, or at the time given (with why, when late). */
export const confirmAct = (
  itemId: string,
  eventId: string,
  occurredAt: string | null = null,
  reason: string | null = null,
) => unwrap(() => api.POST('/api/v1/evidence/confirmations', { body: { itemId, eventId, occurredAt, reason } }));

export const updateNotes = (id: string, notes: string | null, expectedVersion: number) =>
  unwrap(() => api.PUT('/api/v1/evidence/{id}/notes', { params: { path: { id } }, body: { notes, expectedVersion } }));

/** One item of a refused batch (422 `evidence.batch.refused`): its tag, or the id sent for one not found, and why. */
export interface BatchRefusal {
  item: string;
  code: string;
  message: string;
}

export const batchRefusedCode = 'evidence.batch.refused';

/** The items a refused batch names, when the error is one; nothing was recorded. */
export function batchRefusals(error: unknown): BatchRefusal[] | undefined {
  if (!isProblem(error, batchRefusedCode)) return undefined;
  const refusals = (error.problem as { refusals?: unknown }).refusals;
  return Array.isArray(refusals) ? (refusals as BatchRefusal[]) : [];
}
