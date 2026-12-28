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

type Wire<Name extends keyof components['schemas']> = components['schemas'][Name];

/**
 * What the server always sends of an item the user sees, and never of one it tells them of by its tag alone (`tagOnly`, roadmap 1.20): the
 * contract has one shape for both, with those fields nullable, and the two are told apart here, so no screen reads a field that is not there.
 */
export type Seen<T extends { tagOnly: boolean }, Always extends keyof T> = Omit<T, Always | 'tagOnly'> & {
  [K in Always]-?: NonNullable<T[K]>;
} & { tagOnly: false };

/** An item from a report a court sealed, to a user who may not open the report: its tag, its shelf (null while it is on none) and that it is under a legal hold. */
export type TagOnlyItem = Pick<Wire<'EvidenceItemDto'>, 'id' | 'tagNumber' | 'locationId' | 'locationPath'> & {
  tagOnly: true;
};

export type EvidenceItem = Seen<
  Wire<'EvidenceItemDto'>,
  | 'custodyReason'
  | 'categoryCode'
  | 'retentionClass'
  | 'intakeCopy'
  | 'quantity'
  | 'submittedByUserId'
  | 'submittedByName'
  | 'submittedAtUtc'
  | 'status'
  | 'lastSequence'
  | 'version'
>;
export type EvidenceListItem = Seen<
  Wire<'EvidenceItemListItemDto'>,
  | 'status'
  | 'custodyReason'
  | 'categoryCode'
  | 'retentionClass'
  | 'propertyDescriptionCode'
  | 'submittedByUserId'
  | 'submittedAtUtc'
  | 'version'
>;
export type EvidencePage = Omit<Wire<'PagedResultOfEvidenceItemListItemDto'>, 'items'> & {
  items: (EvidenceListItem | TagOnlyItem)[];
};
export type EvidenceChain = components['schemas']['EvidenceChainDto'];
export type CustodyEvent = components['schemas']['EvidenceCustodyEventDto'];
export type Endpoint = components['schemas']['EvidenceEndpointDto'];
/** What waits on the user, and what they hold: only there an item may be told by its tag alone. */
export type MyEvidence = Record<Exclude<keyof Wire<'MyEvidenceDto'>, 'holding'>, EvidenceListItem[]> & {
  holding: (EvidenceListItem | TagOnlyItem)[];
};
export type EvidencePerson = components['schemas']['EvidencePersonOptionDto'];
export type EvidenceLocation = components['schemas']['EvidenceLocationDto'];
export type TakeInRequest = components['schemas']['TakeEvidenceInRequest'];
export type TakenIn = components['schemas']['EvidenceTakenIn'];
export type CustodyEventsRequest = components['schemas']['RecordCustodyEventsRequest'];
export type BatchRecorded = components['schemas']['EvidenceBatchRecorded'];
export type ValuesInput = components['schemas']['EvidenceValuesInput'];
export type PicklistItem = components['schemas']['PicklistItemDto'];

export type ActRecorded = components['schemas']['EvidenceActRecorded'];
export type LocationKind = components['schemas']['EvidenceLocationKind'];
export type LocationRequest = components['schemas']['UpdateEvidenceLocationRequest'];
export type CorrectionRequest = components['schemas']['CorrectCustodyEventRequest'];
export type EndpointInput = components['schemas']['EvidenceEndpointInput'];
export type ReclassificationRequest = components['schemas']['RequestReclassificationRequest'];
export type HandOff = components['schemas']['EvidenceHandOffInput'];

/**
 * The list's tabs: every item the user may see, the items they hold, the checkouts past their due date, and the items
 * confirmed missing.
 */
export const EvidenceTabs = ['all', 'mine', 'overdue', 'missing', 'eligible'] as const;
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
  // Beneath `locations`, so a change of the tree refreshes both.
  allLocations: ['evidence', 'locations', 'all'] as const,
};

/** The status the list is asked for: the Missing tab's own, or the filter's. */
const statusOf = (params: EvidenceListParams): EvidenceStatus | undefined =>
  params.tab === 'missing' ? 'Missing' : params.status;

export const evidenceListQuery = (params: EvidenceListParams) =>
  queryOptions({
    queryKey: evidenceKeys.list(params),
    queryFn: async ({ signal }) =>
      (await unwrap(() =>
        api.GET('/api/v1/evidence', {
          signal,
          params: {
            query: {
              Status: statusOf(params),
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
      )) as EvidencePage,
    placeholderData: keepPreviousData,
  });

/**
 * The items taken in from one report that the user may see, for the report's Property card: one page of the largest size,
 * since a report lists far fewer items than that.
 */
export const reportEvidenceQuery = (ownerType: string, ownerId: string) =>
  queryOptions({
    queryKey: evidenceKeys.onReport(ownerType, ownerId),
    // Asked by the report, an item told by its tag alone is never among them.
    queryFn: async ({ signal }) =>
      (await unwrap(() =>
        api.GET('/api/v1/evidence', {
          signal,
          params: { query: { OwnerType: ownerType, OwnerId: ownerId, Sort: EvidenceSort.tag, PageSize: maxPageSize } },
        }),
      )) as Omit<EvidencePage, 'items'> & { items: EvidenceListItem[] },
  });

export const evidenceQuery = (id: string) =>
  queryOptions({
    queryKey: evidenceKeys.detail(id),
    queryFn: async ({ signal }) =>
      (await unwrap(() => api.GET('/api/v1/evidence/{id}', { signal, params: { path: { id } } }))) as
        EvidenceItem | TagOnlyItem,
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
    queryFn: async ({ signal }) =>
      (await unwrap(() => api.GET('/api/v1/evidence/by-tag/{tag}', { signal, params: { path: { tag } } }))) as
        EvidenceListItem | TagOnlyItem,
    retry: false,
  });

export const myEvidenceQuery = queryOptions({
  queryKey: evidenceKeys.mine,
  queryFn: async ({ signal }) => (await unwrap(() => api.GET('/api/v1/evidence/mine', { signal }))) as MyEvidence,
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

/** Every storage location, those no longer in use included: the locations' own page, and where an old act came from. */
export const allLocationsQuery = queryOptions({
  queryKey: evidenceKeys.allLocations,
  queryFn: ({ signal }) =>
    unwrap(() => api.GET('/api/v1/evidence-locations', { signal, params: { query: { includeInactive: true } } })),
});

export const createLocation = (body: Omit<LocationRequest, 'expectedVersion'> & { parentId: string | null }) =>
  unwrap(() => api.POST('/api/v1/evidence-locations', { body }));

export const updateLocation = (id: string, body: LocationRequest) =>
  unwrap(() => api.PUT('/api/v1/evidence-locations/{id}', { params: { path: { id } }, body }));

/** Moves a location with all beneath it under another, or to the top (null). */
export const moveLocation = (id: string, parentId: string | null, expectedVersion: number) =>
  unwrap(() =>
    api.POST('/api/v1/evidence-locations/{id}/move', { params: { path: { id } }, body: { parentId, expectedVersion } }),
  );

export const deactivateLocation = (id: string) =>
  unwrap(() => api.POST('/api/v1/evidence-locations/{id}/deactivate', { params: { path: { id } } }));

export const reactivateLocation = (id: string) =>
  unwrap(() => api.POST('/api/v1/evidence-locations/{id}/reactivate', { params: { path: { id } } }));

/** The starter locations and the evidence lists' default items, for an agency that has none of them. */
export const addEvidenceDefaults = () => unwrap(() => api.POST('/api/v1/evidence-defaults'));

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

/** A custodian sets an earlier event aside, or says where it really came from and went to, with the reason (D6). */
export const correctEvent = (id: string, eventId: string, body: CorrectionRequest) =>
  unwrap(() =>
    api.POST('/api/v1/evidence/{id}/custody-events/{eventId}/correction', { params: { path: { id, eventId } }, body }),
  );

export const requestReclassification = (id: string, body: ReclassificationRequest) =>
  unwrap(() => api.POST('/api/v1/evidence/{id}/reclassification', { params: { path: { id } }, body }));

/** Someone other than whoever asked confirms the reclassification, or declines it with the reason (D2). */
export const answerReclassification = (id: string, requestEventId: string, confirm: boolean, reason: string | null) =>
  unwrap(() =>
    api.POST('/api/v1/evidence/{id}/reclassification/confirm', {
      params: { path: { id } },
      body: { requestEventId, confirm, reason },
    }),
  );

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

// The files the server prints (each logged under its output number): what `fetchFile` sends (api/download.ts).

/** Barcode labels for up to 200 items, by tag, on the agency's label stock. */
export const printItemLabels = (tags: string[]) => () =>
  api.POST('/api/v1/evidence/labels', { body: { tags }, parseAs: 'blob' });

export const printLocationLabels = (locationIds: string[]) => () =>
  api.POST('/api/v1/evidence-locations/labels', { body: { locationIds }, parseAs: 'blob' });

/** The receipt of one hand-off, for every item handed over in that act. */
export const printReceipt = (handOffs: HandOff[]) => () =>
  api.POST('/api/v1/evidence/receipts', { body: { handOffs }, parseAs: 'blob' });

/** An item's chain of custody for court; `recipient` is who the copy is for, if said. */
export const printChain = (id: string, recipient: string | null) => () =>
  api.POST('/api/v1/evidence/{id}/print', { params: { path: { id } }, body: { recipient }, parseAs: 'blob' });

/** The list as filtered and sorted, every page of it, as CSV. */
export const exportEvidence = (params: EvidenceListParams) => () =>
  api.POST('/api/v1/evidence/export', {
    body: {
      status: statusOf(params) ?? null,
      custodyReason: params.reason ?? null,
      locationId: params.location ?? null,
      heldByMe: params.tab === 'mine' ? true : null,
      overdue: params.tab === 'overdue' ? true : null,
      ownerType: params.ownerId ? (params.ownerType ?? null) : null,
      ownerId: params.ownerId ?? null,
      sort: params.sort,
      descending: params.desc,
    },
    parseAs: 'blob',
  });
