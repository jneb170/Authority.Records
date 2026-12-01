// Warrants over /api/v1/warrants (Modules.Records.UI/Api/WarrantApiEndpoints.cs). One query-key factory, so a later
// write invalidates exactly what it changed. A warrant, court case or record number never travels in a URL: the list
// always asks with POST /warrants/search, the number in its body (#342; Documents/specs/1.16-warrants.md, "HTTP API").
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import type { LockRoutes } from '../../locks/useRecordLock';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import type { StateFileOwner, WarrantStatus } from './labels';

type Schemas = components['schemas'];
export type Warrant = Schemas['WarrantDto'];
export type WarrantListItem = Schemas['WarrantListItemDto'];
export type WarrantOptions = Schemas['WarrantOptionsDto'];
export type WarrantDetails = Schemas['WarrantDetailsRequest'];

/** What the list needs: "Active" by default, every status, or one (listSearch.ts). */
export type StatusChoice = WarrantStatus | 'All';

/** The list's "Needs" filter: one of the worklists the server keeps (GetWarrantsPageQuery). */
export type NeedsChoice = 'attention' | 'check' | 'expiry' | 'clear';

/** The list's filters, sort and page: in the URL (listSearch.ts), but `q` in the history entry's state (typedSearch.ts). */
export interface WarrantListParams {
  /** A warrant, court case or record number, typed: never in the URL. */
  q?: string | undefined;
  status: StatusChoice;
  needs?: NeedsChoice | undefined;
  typeId?: string | undefined;
  owner?: StateFileOwner | undefined;
  /** Warrants on this person (a name id: the only thing about a person in the URL). */
  nameId?: string | undefined;
  /** The validation worklist's window: due within this many days of today (0: overdue or due today). */
  dueWithin?: number | undefined;
  sort: string;
  desc: boolean;
  page: number;
  size: number;
}

/** The server's sort keys (WarrantSortFields). */
export const WarrantSort = {
  received: 'received',
  issued: 'issued',
  recordNumber: 'num',
} as const;

export const warrantKeys = {
  all: ['warrants'] as const,
  list: (params: WarrantListParams) => ['warrants', 'list', params] as const,
  detail: (id: string) => ['warrants', 'detail', id] as const,
  byNumber: (n: number) => ['warrants', 'by-number', n] as const,
  options: ['warrants', 'options'] as const,
  // Where an officer meets the person (PR 6): under `all`, so a service or a closing recorded anywhere refreshes them.
  onName: (nameId: string) => ['warrants', 'on-name', nameId] as const,
  markers: (nameIds: readonly string[]) => ['warrants', 'markers', nameIds] as const,
  servedBy: (arrestId: string) => ['warrants', 'served-by', arrestId] as const,
};

export type WarrantOnName = Schemas['WarrantOnNameDto'];
export type WarrantMarker = Schemas['ActiveWarrantMarkerDto'];

/**
 * The agency's warrants on a person (D29), as their name record shows them: a restricted notice first (one at most,
 * however many sealed warrants stand behind it), then the active ones, cautions first on each, then the closed ones. Needs
 * warrant.read and name.read; a screen asks only with both.
 */
export const warrantsOnNameQuery = (nameId: string) =>
  queryOptions({
    queryKey: warrantKeys.onName(nameId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/names/{id}/warrants', { signal, params: { path: { id: nameId } } })),
  });

/** The most names one marker request takes (GetActiveWarrantsForNamesQueryValidator.MaxNames). */
export const markerBatch = 100;

/**
 * Which of a list's names have an active warrant the reader can see, or a restricted one (D21, D29): one POST per
 * hundred names, so the ids stay out of URLs and a page of 200 is still covered. Names with none are left out.
 */
export const warrantMarkersQuery = (nameIds: readonly string[]) =>
  queryOptions({
    queryKey: warrantKeys.markers(nameIds),
    queryFn: async ({ signal }) => {
      const batches: string[][] = [];
      for (let i = 0; i < nameIds.length; i += markerBatch) batches.push(nameIds.slice(i, i + markerBatch));
      const answers = await Promise.all(
        batches.map((ids) =>
          unwrap(() => api.POST('/api/v1/warrants/active-for-names', { signal, body: { nameIds: ids } })),
        ),
      );
      return answers.flat();
    },
  });

/** The warrants an arrest served (D15): the arrest page lists them once the service is recorded. */
export const warrantsServedByQuery = (arrestId: string) =>
  queryOptions({
    queryKey: warrantKeys.servedBy(arrestId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/arrests/{id}/warrants', { signal, params: { path: { id: arrestId } } })),
  });

/** The search body for the list's filters (WarrantSearchRequest). */
export function searchBody(params: WarrantListParams): Schemas['WarrantSearchRequest'] {
  return {
    search: params.q || undefined,
    status: params.status === 'All' ? undefined : [params.status],
    needsAttention: params.needs === 'attention' ? true : undefined,
    checkPending: params.needs === 'check' ? true : undefined,
    pastStatedExpiry: params.needs === 'expiry' ? true : undefined,
    stateClearPending: params.needs === 'clear' ? true : undefined,
    typeId: params.typeId,
    stateFileOwner: params.owner,
    subjectNameId: params.nameId,
    validationDueWithinDays: params.dueWithin,
    sort: params.sort,
    descending: params.desc,
    page: params.page,
    pageSize: params.size,
  };
}

export const warrantListQuery = (params: WarrantListParams) =>
  queryOptions({
    queryKey: warrantKeys.list(params),
    queryFn: ({ signal }) => unwrap(() => api.POST('/api/v1/warrants/search', { signal, body: searchBody(params) })),
    placeholderData: keepPreviousData,
  });

export const warrantQuery = (id: string) =>
  queryOptions({
    queryKey: warrantKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/warrants/{id}', { signal, params: { path: { id } } })),
  });

/** One warrant by its record number: the audit log and the command palette link by number. */
export const warrantByNumberQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: warrantKeys.byNumber(recordNumber),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/warrants/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } }),
      ),
  });

/** The agency's lists (types for its state, cautions, bond types, attempt results), extradition and the settings. */
export const warrantOptionsQuery = () =>
  queryOptions({
    queryKey: warrantKeys.options,
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/warrants/options', { signal })),
    staleTime: 5 * 60_000,
  });

/** Enters a warrant: 201 with its id, record number and advisories (a writer who cannot read gets the number only). */
export const createWarrant = (details: WarrantDetails) =>
  unwrap(() => api.POST('/api/v1/warrants', { body: { details } }));

/** The new warrant's id, when the answer carries it. */
export const createdWarrantId = (result: unknown): string | undefined =>
  typeof result === 'object' && result !== null && 'id' in result && typeof result.id === 'string'
    ? result.id
    : undefined;

/**
 * The create's advisories (a possible duplicate, D25), kept for the page the new warrant opens on: a read of the
 * warrant does not repeat them. Outside warrantKeys.all, and never fetched: only the create sets it.
 */
export const createdAdvisoriesKey = (id: string) => ['warrant-created-advisories', id] as const;

/** Corrects a warrant under the lock: the warrant read back, with the update's advisories and the next version. */
export const saveWarrant = (id: string, details: WarrantDetails, expectedVersion: string | undefined) =>
  unwrap(() =>
    api.PUT('/api/v1/warrants/{id}', {
      params: { path: { id } },
      body: { details, expectedVersion: expectedVersion ?? null },
    }),
  );

/**
 * The history's routes (and their withdrawals), which the server records without the edit lock (D26): a clerk editing
 * the facts can still record service or a recall without renewing the lock first, even after it has lapsed.
 */
const historyRoute = /^\/(confirmations|attempts|locate|service|status|checks|validations|state-file)(\/|$)/;
export const writesWithoutLock = (subPath: string) => historyRoute.test(subPath);

/** The warrant's lock steps; the take-over is takeOverRoutes.ts', next to the release route. */
export const warrantLockRoutes = (id: string): LockRoutes => ({
  writesWithoutLock,
  acquire: () => unwrap(() => api.POST('/api/v1/warrants/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/warrants/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/warrants/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/warrants/${encodeURIComponent(id)}/lock`,
});

const path = (id: string) => ({ params: { path: { id } } });

/**
 * What happens to a warrant (D5, D15 to D19, D31, D33): each its own request, none waiting on the edit lock (D26). An
 * entry answers 201 with its id, a closing entry with the state file reminder; the screen reads the warrant again to
 * show the history as the server has it.
 */
export const historyCalls = {
  confirmation: (id: string, body: Schemas['WarrantConfirmationRequest']) =>
    unwrap(() => api.POST('/api/v1/warrants/{id}/confirmations', { ...path(id), body })),
  attempt: (id: string, body: Schemas['WarrantAttemptRequest']) =>
    unwrap(() => api.POST('/api/v1/warrants/{id}/attempts', { ...path(id), body })),
  locate: (id: string, body: Schemas['WarrantLocateRequest']) =>
    unwrap(() => api.POST('/api/v1/warrants/{id}/locate', { ...path(id), body })),
  service: (id: string, body: Schemas['WarrantServiceRequest']) =>
    unwrap(() => api.POST('/api/v1/warrants/{id}/service', { ...path(id), body })),
  status: (id: string, body: Schemas['WarrantStatusRequest']) =>
    unwrap(() => api.POST('/api/v1/warrants/{id}/status', { ...path(id), body })),
  check: (id: string, body: Schemas['WarrantCheckRequest']) =>
    unwrap(() => api.POST('/api/v1/warrants/{id}/checks', { ...path(id), body })),
  validation: (id: string, body: Schemas['WarrantValidationRequest']) =>
    unwrap(() => api.POST('/api/v1/warrants/{id}/validations', { ...path(id), body })),
  stateFile: (id: string, body: Schemas['WarrantStateFileEntryRequest']) =>
    unwrap(() => api.POST('/api/v1/warrants/{id}/state-file', { ...path(id), body })),
  links: (id: string, body: Schemas['LinkWarrantRecordsRequest']) =>
    unwrap(() => api.PUT('/api/v1/warrants/{id}/links', { ...path(id), body })),
  seal: (id: string, reason: string) =>
    unwrap(() => api.POST('/api/v1/warrants/{id}/seal', { ...path(id), body: { reason } })),
  unseal: (id: string) => unwrap(() => api.POST('/api/v1/warrants/{id}/unseal', path(id))),
  remove: (id: string, reason: string) =>
    unwrap(() => api.DELETE('/api/v1/warrants/{id}', { ...path(id), body: { reason } })),
  withdraw: (id: string, kind: WithdrawableKind, entryId: string, reason: string) => {
    const init = { params: { path: { id, entryId } }, body: { reason } };
    switch (kind) {
      case 'confirmations':
        return unwrap(() => api.POST('/api/v1/warrants/{id}/confirmations/{entryId}/withdraw', init));
      case 'attempts':
        return unwrap(() => api.POST('/api/v1/warrants/{id}/attempts/{entryId}/withdraw', init));
      case 'locate':
        return unwrap(() => api.POST('/api/v1/warrants/{id}/locate/{entryId}/withdraw', init));
      case 'service':
        return unwrap(() => api.POST('/api/v1/warrants/{id}/service/{entryId}/withdraw', init));
      case 'status':
        return unwrap(() => api.POST('/api/v1/warrants/{id}/status/{entryId}/withdraw', init));
      case 'validations':
        return unwrap(() => api.POST('/api/v1/warrants/{id}/validations/{entryId}/withdraw', init));
      case 'state-file':
        return unwrap(() => api.POST('/api/v1/warrants/{id}/state-file/{entryId}/withdraw', init));
    }
  },
};

/** The routes of the entries withdrawn by their own id (a second-party check is never withdrawn, D17). */
export type WithdrawableKind =
  'confirmations' | 'attempts' | 'locate' | 'service' | 'status' | 'validations' | 'state-file';
