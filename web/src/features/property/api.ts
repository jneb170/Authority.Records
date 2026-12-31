// The property index over /api/v1/property and the property on an incident over /api/v1/incidents/{id}/property
// (Modules.Records.UI/Api/PropertyApiEndpoints.cs, roadmap 1.10). One query-key factory, so every mutation invalidates
// exactly what it changed. A serial or owner-applied number never goes into a URL or a query key: the match search and
// the serial search are POSTs whose bodies stay in the component that sends them (spec, "Authorization, visibility
// and audit").
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type PropertyItem = components['schemas']['PropertyItemDto'];
export type PropertyListItem = components['schemas']['PropertyItemListItemDto'];
export type PropertyPage = components['schemas']['PagedResultOfPropertyItemListItemDto'];
export type PropertyDetailsInput = components['schemas']['PropertyItemDetailsInput'];
export type PropertyMatchCandidate = components['schemas']['PropertyMatchCandidateDto'];
export type CreatePropertyRequest = components['schemas']['CreatePropertyItemCommand'];
export type CreatePropertyResult = components['schemas']['CreatePropertyItemResult'];
export type UpdatePropertyResult = components['schemas']['UpdatePropertyItemDetailsResult'];
export type FindPropertyMatchesRequest = components['schemas']['FindPropertyMatchesQuery'];
export type Involvement = components['schemas']['InvolvementDto'];
export type PropertyReports = components['schemas']['PropertyItemReportsDto'];
export type ReportProperty = components['schemas']['ReportPropertyDto'];
export type ReportPropertyFacts = components['schemas']['ReportPropertyFactsInput'];
export type LinkPropertyRequest = components['schemas']['LinkPropertyRequest'];
export type PicklistItem = components['schemas']['PicklistItemDto'];

/** The list's filters, sort and page, as they appear in the URL (see routes.tsx). Never a serial or owner number. */
export interface PropertyListParams {
  /** NIBRS DE 15 code, exact. */
  code?: string | undefined;
  /** NCIC article type code, exact. */
  article?: string | undefined;
  make?: string | undefined;
  model?: string | undefined;
  /** Text in the description. */
  q?: string | undefined;
  /** True: your agency's items that cannot be told apart too (identifiableOnly=false). */
  all?: boolean | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

/** The server's sort keys (PropertyListSortFields). */
export const PropertySort = {
  recordNumber: 'num',
  description: 'description',
  make: 'make',
  created: 'created',
} as const;

/** The picklists the property screens use (PicklistTypes.cs). The item stores codes, matched on `value` (D4). */
export const PropertyPicklists = {
  description: 'PropertyDescription',
  articleType: 'ArticleType',
  gunType: 'GunType',
  gunMake: 'GunMake',
  role: 'PropertyInvolvementRole',
  valueSource: 'PropertyValueSource',
  drugType: 'DrugType',
  drugMeasurement: 'DrugMeasurement',
} as const;

/** The serial's state (PropertySerialStates): None and Unknown are distinct coded states (D7). */
export const SerialStates = { known: 'Known', none: 'None', unknown: 'Unknown' } as const;
export type SerialState = (typeof SerialStates)[keyof typeof SerialStates];

/** NIBRS DE 15 codes with rules of their own (NibrsCodes.Property.cs). */
export const PropertyCodes = { drugs: '10', firearms: '13', money: '20' } as const;

/** DE 14 loss types the incident's rules name (NibrsCodes.Property.cs): a role's `value`. */
export const LossTypes = { damaged: '4', recovered: '5', stolen: '7' } as const;

export const propertyKeys = {
  all: ['property'] as const,
  list: (params: PropertyListParams) => ['property', 'list', params] as const,
  detail: (id: string) => ['property', 'detail', id] as const,
  crossReferences: (id: string) => ['property', 'detail', id, 'cross-references'] as const,
  reports: (id: string) => ['property', 'detail', id, 'reports'] as const,
  // Under the incident's keys too, so a change to the incident (or to its property) refreshes the section.
  onIncident: (incidentId: string) => ['incidents', 'detail', incidentId, 'property'] as const,
};

export const propertyListQuery = (params: PropertyListParams) =>
  queryOptions({
    queryKey: propertyKeys.list(params),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/property', {
          signal,
          params: {
            query: {
              PropertyDescriptionCode: params.code || undefined,
              ArticleTypeCode: params.article || undefined,
              Make: params.make || undefined,
              Model: params.model || undefined,
              DescriptionContains: params.q || undefined,
              IdentifiableOnly: params.all ? false : undefined,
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

export const propertyQuery = (id: string) =>
  queryOptions({
    queryKey: propertyKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/property/{id}', { signal, params: { path: { id } } })),
  });

export const crossReferencesQuery = (id: string) =>
  queryOptions({
    queryKey: propertyKeys.crossReferences(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/property/{id}/cross-references', { signal, params: { path: { id } } })),
  });

/**
 * The caller's agency's reports the item is on. Report types the caller cannot read are withheld and named
 * (`withheldReportTypes`), never shown as none; the list is null when no report type can be read.
 */
export const propertyReportsQuery = (id: string) =>
  queryOptions({
    queryKey: propertyKeys.reports(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/property/{id}/reports', { signal, params: { path: { id } } })),
  });

/** A picklist's active items, in display order (GET /api/v1/picklists/{type}). They change rarely. */
export const picklistQuery = (type: string) =>
  queryOptions({
    queryKey: ['picklists', type],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/picklists/{type}', { signal, params: { path: { type } } })),
    staleTime: 10 * 60_000,
  });

/** Whether a write's answer carries the index's result, not a bare `{ recordNumber }` or nothing. */
function hasField<K extends string>(value: unknown, key: K): value is Record<K, unknown> {
  return typeof value === 'object' && value !== null && key in value;
}

/**
 * Creates an item. 201 with the id, record number and cross-references; for a role that may add property but not
 * read the index, 201 with the record number only (no id: there is nothing it can open).
 */
export const createProperty = async (body: CreatePropertyRequest) => {
  const created: unknown = await unwrap(() => api.POST('/api/v1/property', { body }));
  const recordNumber = hasField(created, 'recordNumber') ? Number(created.recordNumber) : undefined;
  return {
    result: hasField(created, 'id') ? (created as CreatePropertyResult) : undefined,
    recordNumber,
  };
};

/**
 * Saves the details: the changed fields and cross-references, or undefined (204) for a role that may not read.
 * `expectedVersion` is the item's version when the edit began: a save over a newer one is a 409 `concurrency`.
 */
export const saveProperty = async (id: string, details: PropertyDetailsInput, expectedVersion: string | undefined) => {
  const saved: unknown = await unwrap(() =>
    api.PUT('/api/v1/property/{id}', { params: { path: { id } }, body: { details, expectedVersion } }),
  );
  return hasField(saved, 'crossReferences') ? (saved as UpdatePropertyResult) : undefined;
};

/** Deletes the item (it can be restored). Refused while any agency's report has it, or under another user's lock. */
export const deleteProperty = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/property/{id}', { params: { path: { id } } }));

/** Restores a deleted item: its cross-references, or undefined (204) for a role that may not read the index. */
export const restoreProperty = async (id: string) => {
  const restored: unknown = await unwrap(() => api.POST('/api/v1/property/{id}/restore', { params: { path: { id } } }));
  return Array.isArray(restored) ? (restored as PropertyMatchCandidate[]) : undefined;
};

/**
 * Search before create. A POST, so a serial or owner-applied number never travels in a URL; and not a query, so
 * nothing of it becomes a query-cache key or stays in the cache.
 */
export const findPropertyMatches = (body: FindPropertyMatchesRequest, signal?: AbortSignal) =>
  unwrap(() => api.POST('/api/v1/property/matches', { body, signal }));

/** Items whose serial or owner-applied number contains the fragment (at least 4 letters and digits). A POST too. */
export const searchBySerial = (fragment: string, page: number, pageSize: number, signal?: AbortSignal) =>
  unwrap(() => api.POST('/api/v1/property/serial-search', { body: { fragment, page, pageSize }, signal }));

export const propertyLockRoutes = (id: string) => ({
  acquire: () => unwrap(() => api.POST('/api/v1/property/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/property/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/property/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/property/${encodeURIComponent(id)}/lock`,
});

// The property on an incident.

export const incidentPropertyQuery = (incidentId: string) =>
  queryOptions({
    queryKey: propertyKeys.onIncident(incidentId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/property', { signal, params: { path: { id: incidentId } } })),
  });

/** Puts an item on the incident: the entry's id, and `linkedToExisting` when it was there in that role already (200). */
export const linkProperty = (incidentId: string, body: LinkPropertyRequest) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/property', { params: { path: { id: incidentId } }, body }));

/**
 * Saves what the incident says about the item (every fact replaced, drug lines included). `expectedVersion` is the
 * entry's `incidentVersion` when the form opened: a save over a newer version of the incident (a victim's pseudonym
 * withdrawn since) is refused with `concurrency` (roadmap 1.27 follow-up).
 */
export const saveReportFacts = (
  incidentId: string,
  involvementId: string,
  facts: ReportPropertyFacts,
  expectedVersion: string | null,
) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/property/{involvementId}', {
      params: { path: { id: incidentId, involvementId } },
      body: { facts, expectedVersion },
    }),
  );

/** Changes the role or the date: the id of the entry that now holds it (a role change makes a new entry). */
export const changeReportRole = (
  incidentId: string,
  involvementId: string,
  roleId: string,
  involvedOn: string | null,
) =>
  unwrap(() =>
    api.PUT('/api/v1/incidents/{id}/property/{involvementId}/role', {
      params: { path: { id: incidentId, involvementId } },
      body: { roleId, involvedOn },
    }),
  );

/** Replaces the incident's copy of the item with the item as it is now. */
export const refreshReportCopy = (incidentId: string, involvementId: string) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/property/{involvementId}/refresh', {
      params: { path: { id: incidentId, involvementId } },
    }),
  );

/** Takes the item off the incident (kept as history). */
export const unlinkProperty = (incidentId: string, involvementId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/incidents/{id}/property/{involvementId}', {
      params: { path: { id: incidentId, involvementId } },
    }),
  );
