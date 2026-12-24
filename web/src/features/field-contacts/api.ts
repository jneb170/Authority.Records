// Field contacts over /api/v1/field-contacts (Modules.Records.UI/Api/FieldContactApiEndpoints.cs; roadmap 1.17). One
// query-key factory, so a write invalidates exactly what it changed. Nothing a contact says about a person is ever in a
// URL: the list has no typed filter at all.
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
export type StopDataOptions = Schemas['StopDataOptionsDto'];
export type StopAnswers = Schemas['FieldContactStopData'];
export type StopContactRequest = Schemas['StopContactRequest'];
/** The records a contact is tied to (FieldContactLink.RecordTypes). */
export type LinkedRecordType = 'Incident' | 'Arrest' | 'Citation';
/** The records a stop leads to, from which its stop data is recorded (A5). */
export type StopRecordType = Exclude<LinkedRecordType, 'Incident'>;

/** The list's filters and page: all codes, dates of the contacts and choices, so all in the URL (listSearch.ts). */
export interface FieldContactListParams {
  kind?: FieldContactKind | undefined;
  reasonId?: string | undefined;
  /** A code of the state's reasons for a stop. */
  stopReason?: string | undefined;
  status?: FieldContactStatus | undefined;
  /** Waiting for a review: how a reviewer finds the unreviewed until their queue has a screen (PR 8b). */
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
  detail: (id: string) => ['field-contacts', 'detail', id] as const,
  byNumber: (n: number) => ['field-contacts', 'by-number', n] as const,
  options: ['field-contacts', 'options'] as const,
  onRecord: (type: LinkedRecordType, id: string) => ['field-contacts', 'on-record', type, id] as const,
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
