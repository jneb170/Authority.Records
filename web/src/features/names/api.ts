// Names over /api/v1/names (Modules.Records.UI/Api/NameApiEndpoints.cs). One query-key factory, so every mutation
// invalidates exactly what it changed. A name in a response carries its SSN masked (***-**-1234); nothing here
// unmasks or stores it.
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { photosQuery } from '../photos/photosApi';

export type Name = components['schemas']['NameDto'];
export type NamesPage = components['schemas']['PagedResultOfNameDto'];
export type Mugshot = components['schemas']['MugshotDto'];
export type PicklistItem = components['schemas']['PicklistItemDto'];

/** The list's filters, sort and page, as they appear in the URL (see routes.tsx). No identifier is ever one of them. */
export interface NameListParams {
  q?: string | undefined;
  type?: 'Person' | 'Business' | undefined;
  /**
   * An organization's type code (roadmap 1.13, D20), or `none` for the organizations whose type is not recorded. Only
   * with `type` Business.
   */
  org?: string | undefined;
  sex?: string | undefined;
  race?: string | undefined;
  hair?: string | undefined;
  eye?: string | undefined;
  dobFrom?: string | undefined;
  dobTo?: string | undefined;
  ageMin?: number | undefined;
  ageMax?: number | undefined;
  heightMin?: number | undefined;
  heightMax?: number | undefined;
  weightMin?: number | undefined;
  weightMax?: number | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

/** The server's sort keys (NameListSortFields). */
export const NameSort = {
  recordNumber: 'num',
  type: 'type',
  lastName: 'lastname',
  firstName: 'firstname',
  dateOfBirth: 'dob',
  age: 'age',
} as const;

export const nameKeys = {
  all: ['names'] as const,
  list: (params: NameListParams, dobFrom: string | undefined, dobTo: string | undefined) =>
    ['names', 'list', params, dobFrom, dobTo] as const,
  detail: (id: string) => ['names', 'detail', id] as const,
  lastReport: (id: string) => ['names', 'last-report', id] as const,
  /** Set once this screen deleted the name (`markNameDeleted`); never fetched. */
  deleted: (id: string) => ['names', 'deleted', id] as const,
};

/** Records that this session deleted the name, before anything reads it again (`unlessDeleted`). */
export const markNameDeleted = (queryClient: QueryClient, id: string) => {
  // Kept for the session, never garbage-collected: a visit after leaving still says "Name not found" with no read.
  queryClient.setQueryDefaults(nameKeys.deleted(id), { gcTime: Infinity });
  queryClient.setQueryData(nameKeys.deleted(id), true);
};

/**
 * For a read of one name that a deleted name answers with 404: `enabled` evaluated when a fetch is decided, from the
 * cache, so a read set off in the same tick as the delete (an invalidation, a focus) is skipped too, where an
 * `enabled` from the last render would let it through.
 */
export const unlessDeleted = (queryClient: QueryClient, id: string) => () =>
  queryClient.getQueryData<boolean>(nameKeys.deleted(id)) !== true;

/**
 * One page of names. `dobFrom` and `dobTo` are the date-of-birth bounds after the ages were turned into dates
 * (`dateOfBirthRange`), so the request is exactly what the Blazor list sends.
 */
export const nameListQuery = (params: NameListParams, dobFrom: string | undefined, dobTo: string | undefined) =>
  queryOptions({
    queryKey: nameKeys.list(params, dobFrom, dobTo),
    queryFn: ({ signal }) =>
      unwrap(() =>
        // POST /names/search: the GET's filters in a body, so a name or a date of birth never travels in a URL (#342).
        api.POST('/api/v1/names/search', {
          signal,
          body: {
            nameContains: params.q || undefined,
            nameType: params.type,
            ...organizationFilter(params),
            sexId: params.sex,
            raceId: params.race,
            hairColorId: params.hair,
            eyeColorId: params.eye,
            dateOfBirthFrom: dobFrom,
            dateOfBirthTo: dobTo,
            heightInchesMin: params.heightMin,
            heightInchesMax: params.heightMax,
            weightLbsMin: params.weightMin,
            weightLbsMax: params.weightMax,
            sort: params.sort,
            descending: params.desc,
            page: params.page,
            pageSize: params.size,
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

/**
 * The driver's licence search (classic retirement B8b): the whole number, and the state if given, in a POST body,
 * never a URL, a history entry or a query key (an identifier stays out of browser history, proxy logs and the
 * cache's keys). Kept by this screen in memory only, and not cached once nothing shows it (`gcTime` 0). The server matches the number exactly, ignoring case
 * (NameSearchCriteria), and audits the search with the number masked.
 */
export interface NameLicenceSearch {
  /** Which search this is (a counter): the query's key, which never holds the number itself. */
  seq: number;
  number: string;
  stateId: string | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

export const nameLicenceQuery = (search: NameLicenceSearch) =>
  queryOptions({
    // The number stays out of the key, as every identifier does (the possible-matches panel's rule); the counter
    // tells one search from the next.
    queryKey: ['names', 'licence', search.seq, search.stateId, search.sort, search.desc, search.page, search.size],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/names/search', {
          signal,
          body: {
            driversLicenseNumber: search.number,
            driversLicenseStateId: search.stateId,
            sort: search.sort,
            descending: search.desc,
            page: search.page,
            pageSize: search.size,
          },
        }),
      ),
    placeholderData: keepPreviousData,
    gcTime: 0,
  });

/**
 * The list's organization type filter as the search takes it: a type's code, or "type not recorded" (`none`). Sent only
 * with the organization name type, as the screen offers it.
 */
export function organizationFilter(params: Pick<NameListParams, 'type' | 'org'>) {
  if (params.type !== 'Business' || !params.org) return {};
  return params.org === organizationTypeNotRecorded
    ? { organizationTypeNotRecorded: true }
    : { organizationType: params.org };
}

/** The list's `org` value for the organizations whose type is not recorded (roadmap 1.13, D20). */
export const organizationTypeNotRecorded = 'none';

export type OrganizationType = components['schemas']['OrganizationTypeDto'];

/**
 * The fixed organization types and their labels (GET /names/organization-types, roadmap 1.13 D2): the server's list,
 * never one of the screen's own. They change only with a release.
 */
export const organizationTypesQuery = queryOptions({
  queryKey: ['organization-types'],
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/names/organization-types', { signal })),
  staleTime: Infinity,
});

export type SaveOrganizationDetailsRequest = components['schemas']['SaveOrganizationDetailsRequest'];

/**
 * An organization's type and closed date (PUT /names/{id}/organization, roadmap 1.13 D2), under the record's lock and at
 * the version the change began from. Answers the name read back, or undefined (204) for a role that may save but not
 * read.
 */
export const saveOrganizationDetails = (id: string, body: SaveOrganizationDetailsRequest) =>
  unwrap(() => api.PUT('/api/v1/names/{id}/organization', { params: { path: { id } }, body }));

/** One name, read outside the query cache (the profile's "Show the newest version"; `nameQuery` for the cache). */
export const readName = (id: string, signal?: AbortSignal) =>
  unwrap(() => api.GET('/api/v1/names/{id}', { signal, params: { path: { id } } }));

/** A name by its record number (GET /names/by-number/{n}): the by-number route's read, which then opens it by id. */
export const nameByNumberQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: ['names', 'by-number', recordNumber],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/names/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } })),
  });

export const nameQuery = (id: string) =>
  queryOptions({
    queryKey: nameKeys.detail(id),
    queryFn: ({ signal }) => readName(id, signal),
  });

/**
 * The newest report of the user's agency that names the person or organization, among those the user may open (GET
 * /names/{id}/last-report, which needs records.read too).
 */
export const nameLastReportQuery = (id: string) =>
  queryOptions({
    queryKey: nameKeys.lastReport(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/names/{id}/last-report', { signal, params: { path: { id } } })),
  });

export type UpdateNameRequest = components['schemas']['UpdateNameRequest'];

/** Saves the details. Answers the name read back, or undefined (204) for a role that may save but not read. */
export const saveName = (id: string, body: UpdateNameRequest) =>
  unwrap(() => api.PUT('/api/v1/names/{id}', { params: { path: { id } }, body }));

/** Deletes the name (it can be restored). Refused under another user's live lock (409). */
export const deleteName = (id: string) => unwrap(() => api.DELETE('/api/v1/names/{id}', { params: { path: { id } } }));

// Create and the search before create are shared with other areas' "New name" dialogs.
export {
  createName,
  findMatches,
  type CreateNameRequest,
  type CreateNameResponse,
  type FindNameMatchesRequest,
} from '../../api/names';

export const nameLockRoutes = (id: string) => ({
  /** The lock as it stands, read without taking it (1.25 PR 7). */
  state: () => unwrap(() => api.GET('/api/v1/names/{id}/lock', { params: { path: { id } } })),
  acquire: () => unwrap(() => api.POST('/api/v1/names/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/names/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/names/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/names/${encodeURIComponent(id)}/lock`,
});

/** The picklists a name uses (PicklistTypes in Modules.Records.Domain). */
export const NamePicklists = {
  sex: 'Sex',
  race: 'Race',
  ethnicity: 'Ethnicity',
  hairColor: 'HairColor',
  eyeColor: 'EyeColor',
  skinTone: 'SkinTone',
  suffix: 'Suffix',
  state: 'State',
} as const;

/** The agency's active items in one picklist, in display order. They change rarely, so they are kept a while. */
export const picklistQuery = (type: string) =>
  queryOptions({
    queryKey: ['picklists', type],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/picklists/{type}', { signal, params: { path: { type } } })),
    staleTime: 10 * 60_000,
  });

/**
 * The labels of stored picklist values, by id, inactive items and other agencies' items in the jurisdiction included
 * (GET /api/v1/picklist-items, as the Blazor page reads them). Ids that are not a picklist item are left out.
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

/**
 * Users' display names by id (GET /api/v1/users/display-names, which needs records.read): who holds a lock. Names
 * only, the caller's jurisdiction only, at most 100 ids.
 */
export const displayNamesQuery = (ids: string[]) =>
  queryOptions({
    queryKey: ['users', 'display-names', ids],
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/users/display-names', { signal, params: { query: { ids } } })),
    staleTime: 5 * 60_000,
    enabled: ids.length > 0,
  });

export const locationQuery = (id: string) =>
  queryOptions({
    queryKey: ['locations', 'detail', id],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/locations/{id}', { signal, params: { path: { id } } })),
    staleTime: 60_000,
  });

/**
 * The name record as a PDF (POST /names/{id}/report, classic retirement B10): logged as a print, a victim with a pseudonym
 * in force printed without their name and identifiers.
 */
export const printNameReport = (id: string) => () =>
  api.POST('/api/v1/names/{id}/report', { params: { path: { id } }, body: null, parseAs: 'blob' });

/**
 * The list as filtered and sorted, every page of it, as CSV (POST /names/export). `dobFrom` and `dobTo` are the same
 * bounds the list sent (`dateOfBirthRange`), so the file is the list that was shown. The filters go in the body.
 */
export const exportNameList = (params: NameListParams, dobFrom: string | undefined, dobTo: string | undefined) => () =>
  api.POST('/api/v1/names/export', {
    body: {
      nameContains: params.q || undefined,
      nameType: params.type ?? undefined,
      ...organizationFilter(params),
      sexId: params.sex ?? undefined,
      raceId: params.race ?? undefined,
      hairColorId: params.hair ?? undefined,
      eyeColorId: params.eye ?? undefined,
      dateOfBirthFrom: dobFrom ?? undefined,
      dateOfBirthTo: dobTo ?? undefined,
      heightInchesMin: params.heightMin ?? undefined,
      heightInchesMax: params.heightMax ?? undefined,
      weightLbsMin: params.weightMin ?? undefined,
      weightLbsMax: params.weightMax ?? undefined,
      sort: params.sort,
      descending: params.desc,
    },
    parseAs: 'blob',
  });

/** The name's photos, the primary first (GET /api/v1/names/{id}/mugshots, records.read; features/photos). */
export const nameMugshotsQuery = (id: string) => photosQuery({ kind: 'name', id });

export type LicenceScan = components['schemas']['DriversLicenseScanDto'];
export type LicenceScanAddress = components['schemas']['DriversLicenseScanAddress'];
export type LicenceAddressResponse = components['schemas']['LicenceAddressResponse'];

/**
 * Reads a licence or ID card's barcode text (POST /names/licence-scan). Nothing is saved. A POST with the text in
 * the body, and not a query or a mutation, so the scan is never a cache key or kept in the cache.
 */
export const readLicenceScan = (payload: string) =>
  unwrap(() => api.POST('/api/v1/names/licence-scan', { body: { payload } }));

/** Adds the address the card printed to a name, as of the card's issue date (POST /names/{id}/licence-address). */
export const addLicenceAddress = (id: string, address: LicenceScanAddress, issueDate: string | null | undefined) =>
  unwrap(() =>
    api.POST('/api/v1/names/{id}/licence-address', {
      params: { path: { id } },
      body: {
        street1: address.street1 ?? null,
        street2: address.street2 ?? null,
        city: address.city ?? null,
        stateId: address.stateId ?? null,
        postalCode: address.postalCode ?? null,
        countryId: address.countryId ?? null,
        asOf: issueDate ? (issueDate.slice(0, 10) as string) : null,
      },
    }),
  );
