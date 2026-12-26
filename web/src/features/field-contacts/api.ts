// Field contacts over /api/v1/field-contacts (Modules.Records.UI/Api/FieldContactApiEndpoints.cs; roadmap 1.17). One
// query-key factory, so a write invalidates exactly what it changed. Nothing a contact says about a person is ever in a
// URL: the list has no typed filter at all, and the search sends what is typed in its body (contactSearch.ts).
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import type { LockRoutes } from '../../locks/useRecordLock';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { restrictionKeys } from '../../api/restrictions';
import { arrestKeys } from '../arrests/api';
import { citationKeys } from '../citations/api';

type Schemas = components['schemas'];
export type FieldContact = Schemas['FieldContactDto'];
export type FieldContactListItem = Schemas['FieldContactListItemDto'];
export type FieldContactOptions = Schemas['FieldContactOptionsDto'];
export type FieldContactKind = Schemas['FieldContactKind'];
export type FieldContactStatus = Schemas['FieldContactStatus'];
export type FieldContactRole = Schemas['FieldContactPersonRole'];
export type FieldContactLink = Schemas['FieldContactLinkDto'];
export type FieldContactSaved = Schemas['FieldContactSavedDto'];
export type FieldContactRequest = Schemas['FieldContactRequest'];
export type FieldContactRetention = Schemas['FieldContactRetentionDto'];
export type FieldContactHold = Schemas['FieldContactHoldDto'];
export type RetentionRow = Schemas['FieldContactRetentionRowDto'];
export type Disposal = Schemas['FieldContactDisposalDto'];
export type StopDataOptions = Schemas['StopDataOptionsDto'];
export type StopAnswers = Schemas['FieldContactStopData'];
export type StopContactRequest = Schemas['StopContactRequest'];
/** The records a contact is tied to (FieldContactLink.RecordTypes). */
export type LinkedRecordType = 'Incident' | 'Arrest' | 'Citation';
/** The records a stop leads to, from which its stop data is recorded (A5). */
export type StopRecordType = Exclude<LinkedRecordType, 'Incident'>;
/** The index records that list the contacts they are on (D22). */
export type IndexRecordType = 'Name' | 'Vehicle' | 'Location';
/** The retention queue's two views, and a disposal's two lists. */
export type RetentionView = NonNullable<Schemas['FieldContactRetentionView']>;
export type DisposalView = NonNullable<Schemas['FieldContactDisposalView']>;

/** The list's filters and page: all codes, dates of the contacts and choices, so all in the URL (listSearch.ts). */
export interface FieldContactListParams {
  kind?: FieldContactKind | undefined;
  reasonId?: string | undefined;
  /** A code of the state's reasons for a stop. */
  stopReason?: string | undefined;
  status?: FieldContactStatus | undefined;
  /** Waiting for a review: the review queue's own screen is this list, asked this way. */
  waiting: boolean;
  /** Reported by the signed-in user. */
  mine: boolean;
  /** Stops that hold no stop data. */
  noStopData: boolean;
  from?: string | undefined;
  to?: string | undefined;
  /** Deleted contacts in place of the others, for those who may see them. */
  deleted: boolean;
  page: number;
  size: number;
}

export const fieldContactKeys = {
  all: ['field-contacts'] as const,
  list: (params: FieldContactListParams, me: string) => ['field-contacts', 'list', params, me] as const,
  reviewQueue: (page: number, size: number) => ['field-contacts', 'review-queue', page, size] as const,
  detail: (id: string) => ['field-contacts', 'detail', id] as const,
  byNumber: (n: number) => ['field-contacts', 'by-number', n] as const,
  options: ['field-contacts', 'options'] as const,
  onRecord: (type: LinkedRecordType, id: string) => ['field-contacts', 'on-record', type, id] as const,
  onIndex: (type: IndexRecordType, id: string, page: number, size: number) =>
    ['field-contacts', 'on-index', type, id, page, size] as const,
  searches: ['field-contacts', 'search'] as const,
  retention: (view: RetentionView, page: number, size: number) =>
    ['field-contacts', 'retention', view, page, size] as const,
  retained: (id: string) => ['field-contacts', 'retained', id] as const,
  disposals: (view: DisposalView, page: number, size: number) =>
    ['field-contacts', 'disposals', view, page, size] as const,
};

/**
 * Reads again what a change to a contact can change: the contacts, their marks (a juvenile on one marks it Juvenile), and the
 * citations and arrests, whose own reads and lists say whether their stop's data is missing. Only what is on screen is read now; the rest when it is next shown.
 */
export const contactsChanged = (queryClient: QueryClient) =>
  Promise.all(
    [fieldContactKeys.all, restrictionKeys.type('field-contacts'), citationKeys.all, arrestKeys.all].map((queryKey) =>
      queryClient.invalidateQueries({ queryKey }),
    ),
  );

/** The list, newest first (the server has no other order). `me` is the signed-in user, whom `mine` asks for. */
export const fieldContactListQuery = (params: FieldContactListParams, me: string) =>
  queryOptions({
    queryKey: fieldContactKeys.list(params, me),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/field-contacts', {
          signal,
          params: {
            query: {
              Kind: params.kind ? [params.kind] : undefined,
              ReasonId: params.reasonId,
              StopReason: params.stopReason,
              Status: params.status,
              AwaitingReview: params.waiting || undefined,
              ReportingOfficerUserId: params.mine ? me : undefined,
              HasStopData: params.noStopData ? false : undefined,
              From: params.from,
              To: params.to,
              Deleted: params.deleted || undefined,
              PageNumber: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

/** What waits for this user to review, the longest waiting first: nothing the review would refuse. Needs fieldcontact.review. */
export const reviewQueueQuery = (page: number, size: number) =>
  queryOptions({
    queryKey: fieldContactKeys.reviewQueue(page, size),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/field-contacts/review-queue', {
          signal,
          params: { query: { pageNumber: page, pageSize: size } },
        }),
      ),
    placeholderData: keepPreviousData,
  });

export const fieldContactQuery = (id: string) =>
  queryOptions({
    queryKey: fieldContactKeys.detail(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/field-contacts/{id}', { signal, params: { path: { id } } })),
  });

/** One contact by its record number: the audit log, a name's links and the command palette link by number. */
export const fieldContactByNumberQuery = (recordNumber: number) =>
  queryOptions({
    queryKey: fieldContactKeys.byNumber(recordNumber),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/field-contacts/by-number/{recordNumber}', { signal, params: { path: { recordNumber } } }),
      ),
  });

/**
 * What a form offers the agency: the kinds, its reasons, roles and actions, and `stopData`, the questions its state asks
 * about a motor vehicle stop (null where it asks none, and then nothing of a stop's data is shown). Needs
 * fieldcontact.read.
 */
export const fieldContactOptionsQuery = () =>
  queryOptions({
    queryKey: fieldContactKeys.options,
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/field-contacts/options', { signal })),
    staleTime: 5 * 60_000,
  });

/** The contacts linked to a report that the reader can see, newest first. Needs fieldcontact.read and the report's read. */
export const contactsOnRecordQuery = (type: LinkedRecordType, id: string) =>
  queryOptions({
    queryKey: fieldContactKeys.onRecord(type, id),
    queryFn: ({ signal }) => {
      const init = { signal, params: { path: { id } } };
      switch (type) {
        case 'Incident':
          return unwrap(() => api.GET('/api/v1/incidents/{id}/field-contacts', init));
        case 'Arrest':
          return unwrap(() => api.GET('/api/v1/arrests/{id}/field-contacts', init));
        case 'Citation':
          return unwrap(() => api.GET('/api/v1/citations/{id}/field-contacts', init));
      }
    },
  });

/**
 * The contacts a person, a vehicle or a place is on, newest first, each naming one person (D9). `withheld` is a name's
 * only: the person is on a contact that shows them by a pseudonym, which is neither listed nor counted. A vehicle's list
 * leaves such a contact out and does not say so, since the reader is not told there is a pseudonym at all. Needs
 * fieldcontact.read and the index record's own read.
 */
export const contactsOnIndexQuery = (type: IndexRecordType, id: string, page: number, size: number) =>
  queryOptions({
    queryKey: fieldContactKeys.onIndex(type, id, page, size),
    queryFn: async ({ signal }) => {
      const init = { signal, params: { path: { id }, query: { pageNumber: page, pageSize: size } } };
      switch (type) {
        case 'Name':
          return unwrap(() => api.GET('/api/v1/names/{id}/field-contacts', init));
        case 'Vehicle':
          return {
            contacts: await unwrap(() => api.GET('/api/v1/vehicles/{id}/field-contacts', init)),
            withheld: false,
          };
        case 'Location':
          return {
            contacts: await unwrap(() => api.GET('/api/v1/locations/{id}/field-contacts', init)),
            withheld: false,
          };
      }
    },
    placeholderData: keepPreviousData,
  });

/** The list's rows as a CSV file, with the list's own filters. Needs records.export. */
export const exportContactList = (params: FieldContactListParams, me: string) => () =>
  api.POST('/api/v1/field-contacts/export', {
    body: {
      kind: params.kind ? [params.kind] : null,
      reasonId: params.reasonId ?? null,
      stopReason: params.stopReason ?? null,
      status: params.status ?? null,
      awaitingReview: params.waiting || null,
      reportingOfficerUserId: params.mine ? me : null,
      hasStopData: params.noStopData ? false : null,
      from: params.from ?? null,
      to: params.to ?? null,
      deleted: params.deleted || null,
    },
    parseAs: 'blob',
  });

/** Contacts past their period that nothing keeps, or those on hold (PR 6a). Needs fieldcontact.manage. */
export const retentionQueueQuery = (view: RetentionView, page: number, size: number) =>
  queryOptions({
    queryKey: fieldContactKeys.retention(view, page, size),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/field-contacts/retention-queue', {
          signal,
          params: { query: { view, pageNumber: page, pageSize: size } },
        }),
      ),
    placeholderData: keepPreviousData,
  });

/** A contact opened from the queue: at its own address an expired one answers 404. The same view, with no steps. */
export const retainedContactQuery = (id: string) =>
  queryOptions({
    queryKey: fieldContactKeys.retained(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/field-contacts/retention-queue/{id}', { signal, params: { path: { id } } })),
  });

/** The proposals to dispose of expired contacts, or the agency's record of those carried out (PR 6b). */
export const disposalsQuery = (view: DisposalView, page: number, size: number) =>
  queryOptions({
    queryKey: fieldContactKeys.disposals(view, page, size),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/field-contacts/disposals', {
          signal,
          params: { query: { view, pageNumber: page, pageSize: size } },
        }),
      ),
    placeholderData: keepPreviousData,
  });

const path = (id: string) => ({ params: { path: { id } } });

/** Each write answers where the contact stands, with the version the next one sends. */
export const contactCalls = {
  create: (details: FieldContactRequest) => unwrap(() => api.POST('/api/v1/field-contacts', { body: { details } })),
  save: (id: string, details: FieldContactRequest, expectedVersion: string | null, reason: string | null) =>
    unwrap(() => api.PUT('/api/v1/field-contacts/{id}', { ...path(id), body: { details, reason, expectedVersion } })),
  saveStopData: (id: string, stopData: StopAnswers, expectedVersion: string | null, reason: string | null) =>
    unwrap(() =>
      api.PUT('/api/v1/field-contacts/{id}/stop-data', { ...path(id), body: { stopData, reason, expectedVersion } }),
    ),
  submit: (id: string, expectedVersion: string) =>
    unwrap(() => api.POST('/api/v1/field-contacts/{id}/submit', { ...path(id), body: { expectedVersion } })),
  review: (id: string, expectedVersion: string) =>
    unwrap(() => api.POST('/api/v1/field-contacts/{id}/review', { ...path(id), body: { expectedVersion } })),
  returnToOfficer: (id: string, reason: string, expectedVersion: string) =>
    unwrap(() => api.POST('/api/v1/field-contacts/{id}/return', { ...path(id), body: { reason, expectedVersion } })),
  link: (id: string, recordType: LinkedRecordType, recordId: string, reason: string | null) =>
    unwrap(() =>
      api.POST('/api/v1/field-contacts/{id}/links', { ...path(id), body: { recordType, recordId, reason } }),
    ),
  unlink: (id: string, recordType: string, recordId: string, reason: string | null) =>
    unwrap(() =>
      api.DELETE('/api/v1/field-contacts/{id}/links/{recordType}/{recordId}', {
        params: { path: { id, recordType, recordId } },
        body: { reason },
      }),
    ),
  remove: (id: string, reason: string) =>
    unwrap(() => api.DELETE('/api/v1/field-contacts/{id}', { ...path(id), body: { reason } })),
  restore: (id: string) => unwrap(() => api.POST('/api/v1/field-contacts/{id}/restore', path(id))),
};

/** Holds and disposal (PRs 6a, 6b): none of them takes the contact's edit lock. */
export const retentionCalls = {
  hold: (id: string, reason: string | null, reviewOn: string | null) =>
    unwrap(() => api.POST('/api/v1/field-contacts/{id}/holds', { ...path(id), body: { reason, reviewOn } })),
  release: (id: string, holdId: string, reason: string) =>
    unwrap(() =>
      api.DELETE('/api/v1/field-contacts/{id}/holds/{holdId}', { params: { path: { id, holdId } }, body: { reason } }),
    ),
  propose: (fieldContactIds: string[], scheduleItem: string | null, reason: string | null) =>
    unwrap(() => api.POST('/api/v1/field-contacts/disposals', { body: { fieldContactIds, scheduleItem, reason } })),
  confirm: (disposalId: string, expectedVersion: string) =>
    unwrap(() =>
      api.POST('/api/v1/field-contacts/disposals/{id}/confirm', { ...path(disposalId), body: { expectedVersion } }),
    ),
  withdraw: (disposalId: string) =>
    unwrap(() => api.POST('/api/v1/field-contacts/disposals/{id}/withdraw', path(disposalId))),
};

/** Records the stop a citation or an arrest came from, or links one already recorded (`stopNumber`). */
export const recordStopContact = (type: StopRecordType, id: string, body: StopContactRequest) =>
  type === 'Citation'
    ? unwrap(() => api.POST('/api/v1/citations/{id}/stop-contact', { ...path(id), body }))
    : unwrap(() => api.POST('/api/v1/arrests/{id}/stop-contact', { ...path(id), body }));

/** The contact's lock steps; the take-over is takeOverRoutes.ts', next to the release route. */
export const fieldContactLockRoutes = (id: string): LockRoutes => ({
  acquire: () => unwrap(() => api.POST('/api/v1/field-contacts/{id}/lock', path(id))),
  renew: () => unwrap(() => api.POST('/api/v1/field-contacts/{id}/lock/renew', path(id))),
  release: () => unwrap(() => api.DELETE('/api/v1/field-contacts/{id}/lock', path(id))),
  releaseUrl: `/api/v1/field-contacts/${encodeURIComponent(id)}/lock`,
});

/**
 * One step of a contact that needs its lock (submit, review, return, a link) from a page that is not editing: the lock is
 * taken, the step sent and the lock let go. A lock this user holds already (another tab edits) is left as it was.
 * `keepLock` says so; the page knows from the contact's own read.
 */
export async function underLock<T>(id: string, keepLock: boolean, step: () => Promise<T>): Promise<T> {
  const routes = fieldContactLockRoutes(id);
  await routes.acquire();
  try {
    return await step();
  } finally {
    // A release that fails leaves a lock that expires by itself; the step's own answer is what counts.
    if (!keepLock) await routes.release().catch(() => undefined);
  }
}

/**
 * What a contact's page says first when it opens on one just recorded: that it was saved, or why its last step was
 * refused. Outside fieldContactKeys.all, and never fetched: only the screen that recorded it sets it.
 */
export interface Arrival {
  message: string;
  /** The step the server refused (the submit), whose reason the page shows. */
  refused?: unknown;
}
export const arrivalKey = (id: string) => ['field-contact-arrival', id] as const;
