// Arrests over /api/v1/arrests (Modules.Records.UI/Api/ArrestApiEndpoints.cs). One query-key factory, so every
// mutation invalidates exactly what it changed. The arrestee snapshot's SSN comes back masked (***-**-1234): nothing
// here unmasks, logs or stores it, and no query key or URL ever carries one (Documents/specs/web-arrests.md).
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Arrest = components['schemas']['ArrestDto'];
export type ArrestsPage = components['schemas']['PagedResultOfArrestDto'];
export type UpdateArrestRequest = components['schemas']['UpdateArrestRequest'];
export type NameSnapshot = components['schemas']['NameSnapshotDto'];
export type NameSnapshotRequest = components['schemas']['NameSnapshotRequest'];
export type RecordCharge = components['schemas']['RecordChargeDto'];
export type ArrestIncidentLink = components['schemas']['IncidentArrestLinkDto'];
export type ArrestTrackingNumbers = components['schemas']['ArrestTrackingDto'];
export type ArrestCustodyRecord = components['schemas']['ArrestCustodyDto'];
export type SaveArrestCustody = components['schemas']['ArrestCustodyRequest'];
/** A juvenile's own parts of the custody record (post-MVP item 6). */
export type JuvenileCustody = components['schemas']['JuvenileCustodyDto'];
/** The arrest's probable cause affidavits (post-MVP item 12), and one of them. */
export type ArrestAffidavits = components['schemas']['ArrestAffidavitsDto'];
export type ArrestAffidavit = components['schemas']['ArrestAffidavitDto'];
export type AffidavitSworn = components['schemas']['AffidavitSwornRequest'];
export type ArrestReview = components['schemas']['ArrestReviewDto'];
export type ArrestReadiness = components['schemas']['ArrestReadinessDto'];

/** The list's filters, sort and page: in the URL (listSearch.ts), but `q` in the history entry's state (typedSearch.ts). */
export interface ArrestListParams {
  q?: string | undefined;
  from?: string | undefined;
  to?: string | undefined;
  status?: string | undefined;
  /** From a motor vehicle stop whose stop data is missing (1.17, A5). */
  stopDataMissing?: boolean | undefined;
  /** The state's tracking number is missing (post-MVP item 5). */
  trackingMissing?: boolean | undefined;
  /** Held, not seen by a magistrate, and within the warning hours of that limit or past it (arrest to court PR 4). */
  magistrateDue?: boolean | undefined;
  /** Held past the magistrate's limit or a release limit. */
  pastCustodyLimit?: boolean | undefined;
  /** A juvenile's arrest with a time that is close or gone (post-MVP item 6). */
  juvenileDue?: boolean | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

/** The server's sort keys (ArrestListSortFields). */
export const ArrestSort = {
  recordNumber: 'num',
  arrestNum: 'arrestnum',
  suspect: 'suspect',
  arrestedAt: 'arrestedat',
  status: 'status',
} as const;

/** The picklists an arrest uses (PicklistTypes in Modules.Records.Domain). */
export const ArrestPicklists = {
  arrestType: 'ArrestType',
  bookingFacility: 'BookingFacility',
  juvenileProcessingOffice: 'JuvenileProcessingOffice',
  juvenileFacility: 'JuvenileFacility',
  custodyReleaseMethod: 'CustodyReleaseMethod',
  country: 'Country',
  sex: 'Sex',
  race: 'Race',
  ethnicity: 'Ethnicity',
  hairColor: 'HairColor',
  eyeColor: 'EyeColor',
  suffix: 'Suffix',
  state: 'State',
} as const;

export const arrestKeys = {
  all: ['arrests'] as const,
  list: (params: ArrestListParams) => ['arrests', 'list', params] as const,
  detail: (id: string) => ['arrests', 'detail', id] as const,
  byNumber: (n: number) => ['arrests', 'by-number', n] as const,
  charges: (id: string) => ['arrests', 'detail', id, 'charges'] as const,
  incidents: (id: string) => ['arrests', 'detail', id, 'incidents'] as const,
  /** The booking and tracking numbers: under the detail key, so a change of the charges reads them again. */
  tracking: (id: string) => ['arrests', 'detail', id, 'tracking'] as const,
  /** The custody record: under the detail key, so a change of the arrest's time, type or charges reads its clocks again. */
  custody: (id: string) => ['arrests', 'detail', id, 'custody'] as const,
  /** The probable cause affidavits: under the detail key, since each reads the arrest's charges, officer and incident. */
  affidavits: (id: string) => ['arrests', 'detail', id, 'affidavits'] as const,
  narratives: (id: string) => ['arrests', 'detail', id, 'narratives'] as const,
  /** The arrest report's review (roadmap 1.1 PR 7): under the detail key, so every change to the arrest reads it again. */
  review: (id: string) => ['arrests', 'detail', id, 'review'] as const,
  /** What the arrest still lacks (roadmap 2.6): under the detail key, so every change to the arrest reads it again. */
  readiness: (id: string) => ['arrests', 'detail', id, 'readiness'] as const,
  /** Where the agency's rules send it (roadmap 1G.0): under the detail key, so every change to the arrest reads it again. */
  sending: (id: string) => ['arrests', 'detail', id, 'sending'] as const,
  /** Set in this tab's cache once the arrest is deleted here (ArrestActions); never fetched. */
  deleted: (id: string) => ['arrests', 'deleted', id] as const,
};

/** Marks the arrest deleted in this tab, so none of its reads runs again (each would answer 404). */
export const markArrestDeleted = (client: QueryClient, id: string) => {
  // Nothing observes the mark, so it is kept until cleared rather than collected after the default five minutes.
  client.setQueryDefaults(arrestKeys.deleted(id), { gcTime: Infinity });
  client.setQueryData<boolean>(arrestKeys.deleted(id), true);
};

/** Clears the mark once the arrest is restored (the list's Undo). */
export const clearArrestDeleted = (client: QueryClient, id: string) =>
  client.removeQueries({ queryKey: arrestKeys.deleted(id), exact: true });

/**
 * `enabled` for every read of one arrest: a function, so the cache is asked when a fetch is decided (a refetch on
 * focus, an invalidation, a remount) rather than when the screen last rendered.
 */
export const unlessDeleted = (client: QueryClient, id: string) => () =>
  client.getQueryData<boolean>(arrestKeys.deleted(id)) !== true;

export const arrestListQuery = (params: ArrestListParams) =>
  queryOptions({
    queryKey: arrestKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        // POST /arrests/search: the GET's filters in a body, so a suspect's name never travels in a URL (#342).
        api.POST('/api/v1/arrests/search', {
          signal,
          body: {
            suspectContains: params.q || undefined,
            arrestedFrom: params.from || undefined,
            arrestedTo: params.to || undefined,
            status: params.status || undefined,
            stopDataMissing: params.stopDataMissing || undefined,
            trackingMissing: params.trackingMissing || undefined,
            magistrateDue: params.magistrateDue || undefined,
            pastCustodyLimit: params.pastCustodyLimit || undefined,
            juvenileDue: params.juvenileDue || undefined,
            sort: params.sort,
            descending: params.desc,
            page: params.page,
            pageSize: params.size,
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

export const arrestQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/arrests/{id}', { signal, params: { path: { id } } })),
  });

export const arrestByNumberQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: arrestKeys.byNumber(recordNumber),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } })),
  });

export const arrestChargesQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.charges(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/{id}/charges', { signal, params: { path: { id } } })),
  });

export const arrestTrackingQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.tracking(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/{id}/tracking', { signal, params: { path: { id } } })),
  });

/** Saves the numbers by themselves, over the version they were read with; no lock is taken (D4). */
export const saveArrestTracking = (id: string, body: components['schemas']['ArrestTrackingRequest']) =>
  unwrap(() => api.PUT('/api/v1/arrests/{id}/tracking', { params: { path: { id } }, body }));

/** Where the person went, the magistrate and the release, with the clocks as they stood when it was read. */
export const arrestCustodyQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.custody(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/{id}/custody', { signal, params: { path: { id } } })),
  });

/** Saves the whole custody record by itself, over the version it was read with; no lock is taken (D12). */
export const saveArrestCustody = (id: string, body: SaveArrestCustody) =>
  unwrap(() => api.PUT('/api/v1/arrests/{id}/custody', { params: { path: { id } }, body }));

export const arrestAffidavitsQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.affidavits(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/{id}/affidavits', { signal, params: { path: { id } } })),
  });

// Each change of an affidavit answers with the arrest's affidavits as they now stand, or undefined (204) for a role that
// may write but not read them.
type AffidavitsNow = Promise<ArrestAffidavits | undefined>;

/** Starts an affidavit, every charge of the arrest ticked; `replaces` names the sworn one it corrects. */
export const startAffidavit = (id: string, replaces?: string) =>
  unwrap(() =>
    api.POST('/api/v1/arrests/{id}/affidavits', {
      params: { path: { id } },
      body: { replacesAffidavitId: replaces ?? null },
    }),
  ) as AffidavitsNow;

export const saveAffidavitChoices = (
  id: string,
  affidavitId: string,
  body: components['schemas']['AffidavitChoicesRequest'],
) =>
  unwrap(() =>
    api.PUT('/api/v1/arrests/{id}/affidavits/{affidavitId}', { params: { path: { id, affidavitId } }, body }),
  ) as AffidavitsNow;

/** The affidavit to sign on paper; its file is kept, unless it is a draft. */
export const printAffidavit = (id: string, affidavitId: string) => () =>
  api.POST('/api/v1/arrests/{id}/affidavits/{affidavitId}/print', {
    params: { path: { id, affidavitId } },
    body: null,
    parseAs: 'blob',
  });

/** One kept print, as it was printed: of a sworn affidavit, the paper that was signed. */
export const affidavitPrintFile = (id: string, fileId: string) => () =>
  api.GET('/api/v1/arrests/{id}/affidavits/files/{fileId}', { params: { path: { id, fileId } }, parseAs: 'blob' });

export const markAffidavitSworn = (id: string, affidavitId: string, body: AffidavitSworn) =>
  unwrap(() =>
    api.POST('/api/v1/arrests/{id}/affidavits/{affidavitId}/sworn', { params: { path: { id, affidavitId } }, body }),
  ) as AffidavitsNow;

/** Corrects what was recorded of the signing, with the reason; the signed paper and the text stay. */
export const correctAffidavitMarking = (id: string, affidavitId: string, body: AffidavitSworn) =>
  unwrap(() =>
    api.PUT('/api/v1/arrests/{id}/affidavits/{affidavitId}/sworn', { params: { path: { id, affidavitId } }, body }),
  ) as AffidavitsNow;

export const arrestIncidentsQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.incidents(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/{id}/incidents', { signal, params: { path: { id } } })),
  });

export const arrestNarrativesQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.narratives(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/{id}/narratives', { signal, params: { path: { id } } })),
  });

/** Adds a narrative to the arrest, saved at once (arrest.write with records.write, while it could be edited). */
export const addArrestNarrative = (id: string, title: string, content: string, kindId: string | null = null) =>
  unwrap(() =>
    api.POST('/api/v1/arrests/{id}/narratives', { params: { path: { id } }, body: { title, content, kindId } }),
  );

/** The save under the lock. 200 with the arrest, or 204 for a role that may save but not read it. */
export const saveArrest = (id: string, body: UpdateArrestRequest) =>
  unwrap(() => api.PUT('/api/v1/arrests/{id}', { params: { path: { id } }, body })) as Promise<Arrest | undefined>;

/** The incident a new arrest starts from (?incident=), for its number and record number. Needs incident.read. */
export const fromIncidentQuery = (id: string) =>
  queryOptions({
    queryKey: ['incidents', 'detail', id],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/incidents/{id}', { signal, params: { path: { id } } })),
  });

/** The create: 201 with the arrest, or only { recordNumber } for a role that may create but not read arrests. */
export const postArrest = (body: components['schemas']['CreateArrestRequest']) =>
  unwrap(() => api.POST('/api/v1/arrests', { body })) as Promise<Arrest | { recordNumber: number }>;

/**
 * Takes an approved arrest report for editing (the owner's ruling on #501, as an incident report's 1.1 PR 3): opens an
 * amendment with the reason and takes the lock, as `POST /lock` does. Passed to `useRecordLock`'s `startEditing` as the
 * acquire wherever the review's `actions.modifyNeedsAmendment` is set.
 */
export const startArrestAmendment = (id: string, reason: string) =>
  unwrap(() => api.POST('/api/v1/arrests/{id}/amendments', { params: { path: { id } }, body: { reason } }));

/** A plain lock on an approved arrest report, refused: editing it needs a reason (`startArrestAmendment`). */
export const arrestAmendmentRequiredCode = 'arrest.amendment.required';

export const arrestLockRoutes = (id: string) => ({
  acquire: () => unwrap(() => api.POST('/api/v1/arrests/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/arrests/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/arrests/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/arrests/${encodeURIComponent(id)}/lock`,
});

/** Whether the agency requires an item from a picklist (GET /api/v1/picklists/{type}/setting). */
export const picklistSettingQuery = (type: string) =>
  queryOptions({
    queryKey: ['picklists', type, 'setting'],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/picklists/{type}/setting', { signal, params: { path: { type } } })),
    staleTime: 5 * 60_000,
  });

/** The agency's active items in one picklist, in display order. They change rarely, so they are kept a while. */
export const picklistQuery = (type: string) =>
  queryOptions({
    queryKey: ['picklists', type],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/picklists/{type}', { signal, params: { path: { type } } })),
    staleTime: 10 * 60_000,
  });

/**
 * The labels of stored picklist values, by id, retired items and other agencies' items in the jurisdiction included
 * (GET /api/v1/picklist-items). Ids that are not a picklist item are left out.
 */
export const picklistLabelsQuery = (ids: string[]) =>
  queryOptions({
    queryKey: ['picklists', 'labels', ids],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/picklist-items', { signal, params: { query: { ids } } })) as Promise<
        Record<string, string>
      >,
    staleTime: 10 * 60_000,
    enabled: ids.length > 0,
  });

/** Users' display names by id (GET /api/v1/users/display-names): only users in the jurisdiction, by name only. */
export const displayNamesQuery = (ids: string[]) =>
  queryOptions({
    queryKey: ['users', 'display-names', ids],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/users/display-names', { signal, params: { query: { ids } } })) as Promise<
        Record<string, string>
      >,
    staleTime: 5 * 60_000,
    enabled: ids.length > 0,
  });

export type NameResult = components['schemas']['NameDto'];
export type IncidentResult = components['schemas']['IncidentDto'];

/**
 * Names whose name contains the term, for the arrestee search (as the classic NameSearchModal: people only). The
 * term is a name, never an identifier: the caller sends only what safeNameTerm lets through. A name's SSN comes back
 * masked and is never shown in the results.
 */
export const nameSearchQuery = (term: string, orBusiness = false) =>
  queryOptions({
    queryKey: ['names', 'search', term, ...(orBusiness ? ['or-business'] : [])],
    queryFn: ({ signal }) =>
      unwrap(() =>
        // POST /names/search, so a name never travels in a URL (#342).
        api.POST('/api/v1/names/search', {
          signal,
          body: {
            nameContains: term,
            ...(!orBusiness && { nameType: 'Person' }),
            sort: 'lastname',
            descending: false,
            pageSize: 10,
          },
        }),
      ),
    // The picker's minimum (SearchComboBox minLength 2): a shorter term is never sent.
    enabled: term.length >= 2,
    staleTime: 30_000,
  });

/**
 * Incidents an arrest may be linked to whose number, description, CFS or local number contain the term, an exact
 * number first, then newest (POST /incidents/search, so what is typed never travels in a URL). The server leaves out
 * voided and archived incidents, which an arrest is not linked to (incident.link.voided, incident.link.archived).
 */
export const incidentSearchQuery = (term: string) =>
  queryOptions({
    queryKey: ['incidents', 'search', term, 'linkable'],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/incidents/search', {
          signal,
          body: { q: term, pageSize: 10, excludeVoidedAndArchived: true },
        }),
      ),
    enabled: term.length > 0,
    staleTime: 30_000,
  });

/**
 * The list as filtered and sorted, every page of it, as CSV (POST /arrests/export). The filters go in the body, as
 * the list's search sends them, never in the URL; the page is not sent (an export reads every page).
 */
export const exportArrestList = (params: ArrestListParams) => () =>
  api.POST('/api/v1/arrests/export', {
    body: {
      suspectContains: params.q || undefined,
      arrestedFrom: params.from || undefined,
      arrestedTo: params.to || undefined,
      status: params.status || undefined,
      stopDataMissing: params.stopDataMissing || undefined,
      trackingMissing: params.trackingMissing || undefined,
      magistrateDue: params.magistrateDue || undefined,
      pastCustodyLimit: params.pastCustodyLimit || undefined,
      juvenileDue: params.juvenileDue || undefined,
      sort: params.sort,
      descending: params.desc,
    },
    parseAs: 'blob',
  });

/** The arrest's report as a PDF with the agency's default sections (POST /arrests/{id}/report). */
export const printArrestReport = (id: string) => () =>
  api.POST('/api/v1/arrests/{id}/report', { params: { path: { id } }, body: null, parseAs: 'blob' });

/** The arrest report's supervisor review (GET /arrests/{id}/review, roadmap 1.1 PR 7; off unless the agency turns it on). */
export const arrestReviewQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.review(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/arrests/{id}/review', { signal, params: { path: { id } } })),
    retry: false,
  });

/** Where the agency's live rules send the arrest, and what stands in the way (roadmap 1G.0 PR 14). */
export const arrestSendingQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.sending(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/{id}/sending', { signal, params: { path: { id } } })),
    retry: false,
  });

/** What the arrest still lacks that the close policy and the save require (GET /arrests/{id}/readiness, roadmap 2.6). */
export const arrestReadinessQuery = (id: string) =>
  queryOptions({
    queryKey: arrestKeys.readiness(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/{id}/readiness', { signal, params: { path: { id } } })),
    retry: false,
  });

export type ArrestReviewStep = 'submit' | 'approveNow' | 'approve' | 'return' | 'withdraw';

/**
 * Sends one review step; resolves to the review as it now stands, or undefined (204) for a role that may take the step
 * but not read the arrest. Approve, return and withdraw name the pending submission, so a decision on one that has
 * changed meanwhile is refused (`arrest.review.stale`).
 */
export function runArrestReviewStep(
  id: string,
  step: ArrestReviewStep,
  reviewId?: string | null,
  comments?: string,
): Promise<ArrestReview | undefined> {
  const params = { path: { id } };
  switch (step) {
    case 'submit':
      return unwrap(() => api.POST('/api/v1/arrests/{id}/review/submit', { params, body: { approveNow: false } }));
    case 'approveNow':
      return unwrap(() => api.POST('/api/v1/arrests/{id}/review/submit', { params, body: { approveNow: true } }));
    case 'approve':
      return unwrap(() =>
        api.POST('/api/v1/arrests/{id}/review/approve', { params, body: { reviewId: reviewId ?? null, note: null } }),
      );
    case 'return':
      return unwrap(() =>
        api.POST('/api/v1/arrests/{id}/review/return', {
          params,
          body: { reviewId: reviewId ?? null, comments: comments ?? '' },
        }),
      );
    case 'withdraw':
      return unwrap(() =>
        api.POST('/api/v1/arrests/{id}/review/withdraw', { params, body: { reviewId: reviewId ?? null, note: null } }),
      );
  }
}
