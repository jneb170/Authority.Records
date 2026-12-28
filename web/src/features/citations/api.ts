// Citations over /api/v1/citations (Modules.Records.UI/Api/CitationApiEndpoints.cs, #296). One query-key factory, so
// every mutation invalidates exactly what it changed. The defendant snapshot's SSN comes back masked (***-**-1234):
// nothing here unmasks, logs or stores it, and no query key or URL carries one. The description search goes in a POST
// body, never a URL (Documents/specs/web-citations.md, "List").
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Citation = components['schemas']['CitationDto'];
export type CitationsPage = components['schemas']['PagedResultOfCitationDto'];
export type NameSnapshot = components['schemas']['NameSnapshotDto'];
export type RecordCharge = components['schemas']['RecordChargeDto'];
export type CitationIncidentLink = components['schemas']['IncidentCitationLinkDto'];
export type IssueCheck = components['schemas']['CitationIssueCheckResponse'];
export type CitationCorrection = components['schemas']['CitationCorrectionDto'];
export type ViolationFlag = components['schemas']['ViolationFlagDto'];

/** Issued, Pending or "Issued, needs correction": the list's Issued filter, as it appears in the URL. */
export type IssuedFilter = 'issued' | 'pending' | 'correction';

/** The list's filters, sort and page as they appear in the URL (listSearch.ts). The description is not among them. */
export interface CitationListParams {
  from?: string | undefined;
  to?: string | undefined;
  issued?: IssuedFilter | undefined;
  /** From a motor vehicle stop whose stop data is missing (1.17, A5). */
  stopDataMissing?: boolean | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

/** The server's sort keys (CitationListSortFields). */
export const CitationSort = {
  recordNumber: 'num',
  citationNum: 'citationnum',
  description: 'description',
  issueDate: 'issuedate',
  issued: 'issued',
} as const;

/** The picklists a citation uses (PicklistTypes in Modules.Records.Domain). */
export const CitationPicklists = {
  court: 'Court',
  violationSource: 'ViolationSourceType',
  violationGroup: 'ViolationGroup',
  speedBand: 'SpeedBand',
  state: 'State',
  sex: 'Sex',
  race: 'Race',
  ethnicity: 'Ethnicity',
} as const;

export const citationKeys = {
  all: ['citations'] as const,
  list: (params: CitationListParams, description: string | undefined) =>
    ['citations', 'list', params, description ?? null] as const,
  detail: (id: string) => ['citations', 'detail', id] as const,
  byNumber: (n: number) => ['citations', 'by-number', n] as const,
  issueCheck: (id: string) => ['citations', 'detail', id, 'issue-check'] as const,
  charges: (id: string) => ['citations', 'detail', id, 'charges'] as const,
  incidents: (id: string) => ['citations', 'detail', id, 'incidents'] as const,
  narratives: (id: string) => ['citations', 'detail', id, 'narratives'] as const,
  corrections: (id: string) => ['citations', 'detail', id, 'corrections'] as const,
  /** Set in this tab's cache while the citation is being deleted here, and after; never fetched (CitationActions). */
  deleted: (id: string) => ['citations', 'deleted', id] as const,
};

/**
 * Marks the citation deleted in this tab, so none of its reads runs again (each would answer 404). Set before the
 * delete is sent, so a read the lock's release starts cannot reach the server after it; cleared if the delete fails.
 */
export const markCitationDeleted = (client: QueryClient, id: string) => {
  // Nothing observes the mark, so it is kept until cleared rather than collected after the default five minutes.
  client.setQueryDefaults(citationKeys.deleted(id), { gcTime: Infinity });
  client.setQueryData<boolean>(citationKeys.deleted(id), true);
};

/** Clears the mark: the delete failed, the list's Undo restored the citation, or not found's Try again reads it again. */
export const clearCitationDeleted = (client: QueryClient, id: string) =>
  client.removeQueries({ queryKey: citationKeys.deleted(id), exact: true });

/**
 * `enabled` for every read of one citation: a function, so the cache is asked when a fetch is decided (a refetch on
 * focus, an invalidation, a remount) rather than when the screen last rendered.
 */
export const unlessDeleted = (client: QueryClient, id: string) => () =>
  client.getQueryData<boolean>(citationKeys.deleted(id)) !== true;

/** The Issued filter as the API takes it: Issued, Pending, or issued and lacking an element (needs correction). */
export function issuedQuery(issued: IssuedFilter | undefined): { isIssued?: boolean; needsCorrection?: boolean } {
  if (issued === 'issued') return { isIssued: true };
  if (issued === 'pending') return { isIssued: false };
  if (issued === 'correction') return { isIssued: true, needsCorrection: true };
  return {};
}

/**
 * One page of the list. With a description to search, `POST /citations/search` (the text in the body, never in an
 * address); otherwise `GET /citations`. Both take the same filters, sort and page.
 */
export const citationListQuery = (params: CitationListParams, description: string | undefined) =>
  queryOptions({
    queryKey: citationKeys.list(params, description),
    queryFn: ({ signal }) => {
      const filters = {
        issuedFrom: params.from || undefined,
        issuedTo: params.to || undefined,
        ...issuedQuery(params.issued),
        stopDataMissing: params.stopDataMissing || undefined,
        sort: params.sort,
        descending: params.desc,
        page: params.page,
        pageSize: params.size,
      };
      if (description)
        return unwrap(() =>
          api.POST('/api/v1/citations/search', { signal, body: { ...filters, descriptionContains: description } }),
        );
      return unwrap(() =>
        api.GET('/api/v1/citations', {
          signal,
          params: {
            query: {
              IssuedFrom: filters.issuedFrom,
              IssuedTo: filters.issuedTo,
              IsIssued: filters.isIssued,
              NeedsCorrection: filters.needsCorrection,
              StopDataMissing: filters.stopDataMissing,
              Sort: filters.sort,
              Descending: filters.descending,
              Page: filters.page,
              PageSize: filters.pageSize,
            },
          },
        }),
      );
    },
    placeholderData: keepPreviousData,
  });

export const citationQuery = (id: string) =>
  queryOptions({
    queryKey: citationKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/citations/{id}', { signal, params: { path: { id } } })),
  });

export const citationByNumberQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: citationKeys.byNumber(recordNumber),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/citations/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } }),
      ),
  });

/** What keeps the citation from being issued, and what an issued one lacks (the server's words; never worked out here). */
export const issueCheckQuery = (id: string) =>
  queryOptions({
    queryKey: citationKeys.issueCheck(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/citations/{id}/issue-check', { signal, params: { path: { id } } })),
  });

/**
 * The violation boxes a citation may tick, in the entry form's order, with their sections' headings
 * (GET /citations/violation-flags, citation.read). The same for every agency, so read once.
 */
export const violationFlagsQuery = () =>
  queryOptions({
    // Outside citationKeys.all: a citation's save does not change the catalogue.
    queryKey: ['violation-flags'] as const,
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/citations/violation-flags', { signal })),
    staleTime: Infinity,
  });

/** The citation's charges (charge.read). */
export const citationChargesQuery = (id: string) =>
  queryOptions({
    queryKey: citationKeys.charges(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/citations/{id}/charges', { signal, params: { path: { id } } })),
  });

/** The incidents the citation is linked to (403 without incident.read: withheld, never shown as none). */
export const citationIncidentsQuery = (id: string) =>
  queryOptions({
    queryKey: citationKeys.incidents(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/citations/{id}/incidents', { signal, params: { path: { id } } })),
  });

/** The changes saved to the citation after it was issued, newest first: who, when and why (citation.read). */
export const citationCorrectionsQuery = (id: string) =>
  queryOptions({
    queryKey: citationKeys.corrections(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/citations/{id}/corrections', { signal, params: { path: { id } } })),
  });

/** The citation's narratives, in display order (records.read). */
export const citationNarrativesQuery = (id: string) =>
  queryOptions({
    queryKey: citationKeys.narratives(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/citations/{id}/narratives', { signal, params: { path: { id } } })),
  });

/** Adds a narrative to the citation, saved at once (citation.write with records.write, while it is being edited). */
export const addCitationNarrative = (id: string, title: string, content: string, kindId: string | null = null) =>
  unwrap(() =>
    api.POST('/api/v1/citations/{id}/narratives', { params: { path: { id } }, body: { title, content, kindId } }),
  );

const sortedIds = (ids: readonly (string | null | undefined)[]) =>
  [...new Set(ids.filter((x): x is string => Boolean(x)))].sort();

/** Users' display names by id (GET /api/v1/users/display-names, records.read). Unknown ids are left out. */
export const displayNamesQuery = (ids: readonly (string | null | undefined)[]) => {
  const wanted = sortedIds(ids).slice(0, 100);
  return queryOptions({
    queryKey: ['users', 'display-names', wanted] as const,
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/users/display-names', { signal, params: { query: { ids: wanted } } })),
    enabled: wanted.length > 0,
    staleTime: 5 * 60_000,
  });
};

/** Picklist items' labels by id, retired and other agencies' items included (GET /api/v1/picklist-items, picklist.read). */
export const picklistLabelsQuery = (ids: readonly (string | null | undefined)[]) => {
  const wanted = sortedIds(ids);
  return queryOptions({
    queryKey: ['picklists', 'labels', wanted] as const,
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/picklist-items', { signal, params: { query: { ids: wanted } } })),
    enabled: wanted.length > 0,
    staleTime: 10 * 60_000,
  });
};

/** The defendant as cited, from the snapshot: "Last, First", or the business name; undefined when none is recorded. */
export function snapshotName(s: NameSnapshot | null | undefined): string | undefined {
  if (!s?.lastOrBusinessName) return undefined;
  if (s.nameType === 'Business') return s.lastOrBusinessName;
  return [s.lastOrBusinessName, [s.firstName, s.middleName].filter(Boolean).join(' ')].filter(Boolean).join(', ');
}

/** Saves the citation (PUT replaces every part it carries; citationForm.ts builds the body). 204 for a role that may save but not read. */
export const saveCitation = (id: string, body: components['schemas']['UpdateCitationRequest']) =>
  unwrap(() => api.PUT('/api/v1/citations/{id}', { params: { path: { id } }, body })) as Promise<Citation | undefined>;

/**
 * Creates a citation: 201 with the record, or only `{ recordNumber }` for a role that may create but not read. Never
 * sent twice for one press (the screen guards it): whatever happens after it, the citation exists.
 */
export const postCitation = (body: components['schemas']['CreateCitationRequest']) =>
  unwrap(() => api.POST('/api/v1/citations', { body })) as Promise<Citation | { recordNumber: number }>;

/**
 * Issues the citation (citation.write, under the caller's own lock): from then on it is the charging document the
 * defendant holds. Refused with 422 `citation.issue.incomplete` and its `problems` until it carries what is required.
 */
export const issueCitation = (id: string) =>
  unwrap(() => api.POST('/api/v1/citations/{id}/issue', { params: { path: { id } } })) as Promise<Citation | undefined>;

/** Deletes a pending citation (citation.delete); `citation.delete.not-draft` for an issued one. It can be restored. */
export const deleteCitation = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/citations/{id}', { params: { path: { id } } }));

/** Restores a deleted citation (citation.delete): the list's Undo after a delete. */
export const restoreCitation = (id: string) =>
  unwrap(() => api.POST('/api/v1/citations/{id}/restore', { params: { path: { id } } }));

/** The citation's lock routes, for useRecordLock; take-over comes from takeOverRoutes.ts. */
export const citationLockRoutes = (id: string) => ({
  acquire: () => unwrap(() => api.POST('/api/v1/citations/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/citations/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/citations/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/citations/${encodeURIComponent(id)}/lock`,
});

/**
 * The list as filtered and sorted, every page of it, as CSV (POST /citations/export): the filters the list shows,
 * the description search included, in the body and never in the URL.
 */
export const exportCitationList = (params: CitationListParams, description: string | undefined) => () =>
  api.POST('/api/v1/citations/export', {
    body: {
      descriptionContains: description || undefined,
      issuedFrom: params.from || undefined,
      issuedTo: params.to || undefined,
      ...issuedQuery(params.issued),
      stopDataMissing: params.stopDataMissing || undefined,
      sort: params.sort,
      descending: params.desc,
    },
    parseAs: 'blob',
  });
