// Records release over /api/v1 (Modules.Records.UI/Api/ReleaseApiEndpoints.cs; Documents/specs/1.19-records-release.md).
// One query-key factory, so a change invalidates exactly what it changed. The requester's details travel only in the
// bodies of the log and the correction and in the request's read, never in a URL; the queue carries none of them.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import type { DueWindow, RequestStatus } from './labels';

type Schemas = components['schemas'];
export type ReleaseRequestListItem = Schemas['ReleaseRequestListItemDto'];
export type ReleaseRequest = Schemas['ReleaseRequestDto'];
export type ReleaseRequestDates = Schemas['ReleaseRequestDatesDto'];
export type ReleaseCopy = Schemas['ReleaseCopyDto'];
export type ReleaseCopySection = Schemas['ReleaseCopySectionDto'];
export type ReleaseCopyElement = Schemas['ReleaseCopyElementDto'];
export type ReleaseReason = Schemas['ReleaseReasonDto'];
export type ReleaseDecision = Schemas['ReleaseDecisionEntry'];
export type ReleaseSpanInput = Schemas['ReleaseSpanInput'];
export type IssuedReleaseCopy = Schemas['IssuedReleaseCopyDto'];
export type VictimPseudonym = Schemas['VictimPseudonymDto'];
export type LogReleaseRequestBody = Schemas['LogReleaseRequestBody'];
export type UpdateReleaseRequestBody = Schemas['UpdateReleaseRequestBody'];
export type RecordStepBody = Schemas['RecordReleaseRequestStepBody'];
export type ReleaseLetter = Schemas['ReleaseLetterDto'];
export type ReleaseLetterSummary = Schemas['ReleaseLetterSummaryDto'];
export type ReleaseLetterWording = Schemas['ReleaseLetterWordingDto'];
export type SaveLetterBody = Schemas['SaveReleaseLetterBody'];
export type ReleaseFees = Schemas['ReleaseFeesDto'];
export type ReleaseFeeStatement = Schemas['ReleaseFeeStatementDto'];
export type ReleasePayment = Schemas['ReleasePaymentDto'];
export type ReleaseFeeLineEntry = Schemas['ReleaseFeeLineEntry'];
export type StartFeeStatementBody = Schemas['StartReleaseFeeStatementBody'];
export type SaveFeeStatementBody = Schemas['SaveReleaseFeeStatementBody'];
export type RecordPaymentBody = Schemas['RecordReleasePaymentBody'];

/** The queue's status filter: every request not closed (the server's default), one status, or every status. */
export type StatusChoice = RequestStatus | 'NotClosed' | 'All';

/** The queue's filters and page: all in the URL (listSearch.ts); none of them is typed text. */
export interface ReleaseListParams {
  status: StatusChoice;
  due: DueWindow;
  /** Only the requests assigned to the signed-in user. */
  mine: boolean;
  page: number;
  size: number;
}

export const releaseKeys = {
  all: ['release'] as const,
  list: (params: ReleaseListParams, userId: string | undefined) => ['release', 'list', params, userId] as const,
  request: (id: string) => ['release', 'request', id] as const,
  copy: (id: string) => ['release', 'copy', id] as const,
  letter: (requestId: string, letterId: string) => ['release', 'letter', requestId, letterId] as const,
  letterWording: ['release', 'letter-wording'] as const,
  // Under the incident: the incident's own screens may show them too, and a pseudonym changes what a copy shows.
  pseudonyms: (incidentId: string) => ['release', 'pseudonyms', incidentId] as const,
};

const statusesFor = (status: StatusChoice): RequestStatus[] | undefined =>
  status === 'NotClosed'
    ? undefined
    : status === 'All'
      ? ['Open', 'AwaitingClarification', 'RulingRequested', 'Closed']
      : [status];

/** One page of the queue (D9): the earliest date first, each request's next date worked out on today's calendar. */
export const releaseListQuery = (params: ReleaseListParams, userId: string | undefined) =>
  queryOptions({
    queryKey: releaseKeys.list(params, userId),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/release-requests', {
          signal,
          params: {
            // The route's parameter names, as the document spells them (ASP.NET reads them in any case).
            query: {
              Status: statusesFor(params.status),
              Due: params.due,
              AssignedTo: params.mine ? userId : undefined,
              Page: params.page,
              PageSize: params.size,
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
  });

/** One request: its dates with the provisions they come from, its steps and its copies. */
export const releaseRequestQuery = (id: string) =>
  queryOptions({
    queryKey: releaseKeys.request(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/release-requests/{id}', { signal, params: { path: { id } } })),
  });

/** The workbench: a copy's elements as they stand today, read with the caller's permissions. */
export const releaseCopyQuery = (id: string) =>
  queryOptions({
    queryKey: releaseKeys.copy(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/release-copies/{id}', { signal, params: { path: { id } } })),
  });

/** The pseudonyms in force on an incident's persons, with their outstanding duties (records.read and incident.read). */
export const incidentPseudonymsQuery = (incidentId: string) =>
  queryOptions({
    queryKey: releaseKeys.pseudonyms(incidentId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/incidents/{id}/pseudonyms', { signal, params: { path: { id: incidentId } } })),
  });

// ----- Requests ------------------------------------------------------------------------------------------------------

export const logRequest = (body: LogReleaseRequestBody) => unwrap(() => api.POST('/api/v1/release-requests', { body }));

export const correctRequest = (id: string, body: UpdateReleaseRequestBody) =>
  unwrap(() => api.PUT('/api/v1/release-requests/{id}', { params: { path: { id } }, body }));

export const recordStep = (id: string, body: RecordStepBody) =>
  unwrap(() => api.POST('/api/v1/release-requests/{id}/steps', { params: { path: { id } }, body }));

export const closeRequest = (id: string, body: { disposition: string; summary: string; expectedVersion: string }) =>
  unwrap(() => api.POST('/api/v1/release-requests/{id}/close', { params: { path: { id } }, body }));

export const reopenRequest = (id: string, body: { reason: string; expectedVersion: string }) =>
  unwrap(() => api.POST('/api/v1/release-requests/{id}/reopen', { params: { path: { id } }, body }));

/** `userId` null clears the assignment: it is always sent (the route requires it). */
export const assignRequest = (id: string, body: { userId: string | null; expectedVersion: string }) =>
  unwrap(() => api.POST('/api/v1/release-requests/{id}/assign', { params: { path: { id } }, body }));

// ----- Copies --------------------------------------------------------------------------------------------------------

export const createCopy = (
  requestId: string,
  body: { incidentId: string; kind: 'BasicInformation' | 'Report'; fromCopyId?: string },
) => unwrap(() => api.POST('/api/v1/release-requests/{id}/copies', { params: { path: { id: requestId } }, body }));

export const decideCopy = (
  id: string,
  body: {
    decisions: ReleaseDecision[];
    confirmations?: { kind: 'Age' | 'Location'; key: string }[];
    expectedVersion: string;
  },
) => unwrap(() => api.PUT('/api/v1/release-copies/{id}/decisions', { params: { path: { id } }, body }));

export const issueCopy = (id: string, expectedVersion: string) =>
  unwrap(() => api.POST('/api/v1/release-copies/{id}/issue', { params: { path: { id } }, body: { expectedVersion } }));

export const discardCopy = (id: string, body: { reason: string; expectedVersion: string }) =>
  unwrap(() => api.POST('/api/v1/release-copies/{id}/discard', { params: { path: { id } }, body }));

/** The stored PDF of an issued copy, byte for byte as issued (each download is its own Export row). */
export const copyFile = (id: string) => () =>
  api.GET('/api/v1/release-copies/{id}/file', { params: { path: { id } }, parseAs: 'blob' });

// ----- Letters to the requester (Documents/specs/3.4-letters-and-fees.md) -------------------------------------------

const letterPath = (requestId: string, letterId: string) => ({ params: { path: { id: requestId, letterId } } });

/** One letter: what was typed, the letter as it prints, what it still needs. */
export const releaseLetterQuery = (requestId: string, letterId: string) =>
  queryOptions({
    queryKey: releaseKeys.letter(requestId, letterId),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/release-requests/{id}/letters/{letterId}', { signal, ...letterPath(requestId, letterId) }),
      ),
  });

export const startLetter = (requestId: string, kind: string) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/letters', { params: { path: { id: requestId } }, body: { kind } }),
  );

export const saveLetter = (requestId: string, letterId: string, body: SaveLetterBody) =>
  unwrap(() =>
    api.PUT('/api/v1/release-requests/{id}/letters/{letterId}', { ...letterPath(requestId, letterId), body }),
  );

export const finalizeLetter = (
  requestId: string,
  letterId: string,
  body: { textChecked: boolean; expectedVersion: string; textFingerprint: string },
) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/letters/{letterId}/final', { ...letterPath(requestId, letterId), body }),
  );

export const markLetterSent = (
  requestId: string,
  letterId: string,
  body: { sentOn: string; method: string; certifiedMailNumber?: string; expectedVersion: string },
) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/letters/{letterId}/sent', { ...letterPath(requestId, letterId), body }),
  );

export const discardLetter = (requestId: string, letterId: string, body: { reason: string; expectedVersion: string }) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/letters/{letterId}/discard', { ...letterPath(requestId, letterId), body }),
  );

/** The stored PDF of a final letter, byte for byte as it was drawn (each download is its own Export row). */
export const letterFile = (requestId: string, letterId: string) => () =>
  api.GET('/api/v1/release-requests/{id}/letters/{letterId}/file', {
    ...letterPath(requestId, letterId),
    parseAs: 'blob',
  });

// ----- What a request costs (the same specification, part "Fees") --------------------------------------------------
// Every change but the three that start something answers the request read back, with its fees.

const feePath = (requestId: string, statementId: string) => ({ params: { path: { id: requestId, statementId } } });

export const startFeeStatement = (requestId: string, body: StartFeeStatementBody) =>
  unwrap(() => api.POST('/api/v1/release-requests/{id}/fees', { params: { path: { id: requestId } }, body }));

export const saveFeeStatement = (requestId: string, statementId: string, body: SaveFeeStatementBody) =>
  unwrap(() =>
    api.PUT('/api/v1/release-requests/{id}/fees/{statementId}', { ...feePath(requestId, statementId), body }),
  );

export const discardFeeStatement = (requestId: string, statementId: string, expectedVersion: string) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/fees/{statementId}/discard', {
      ...feePath(requestId, statementId),
      body: { expectedVersion },
    }),
  );

/** The estimate's letter to the requester: answers the letter's id. */
export const startFeeLetter = (requestId: string, statementId: string, expectedVersion: string) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/fees/{statementId}/letter', {
      ...feePath(requestId, statementId),
      body: { expectedVersion },
    }),
  );

export const tellFee = (
  requestId: string,
  statementId: string,
  body: { sentOn: string; method: string; expectedVersion: string },
) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/fees/{statementId}/told', { ...feePath(requestId, statementId), body }),
  );

export const recordFeeAnswer = (
  requestId: string,
  statementId: string,
  body: { answer: string; answeredOn: string; expectedVersion: string },
) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/fees/{statementId}/answer', { ...feePath(requestId, statementId), body }),
  );

export const askDeposit = (
  requestId: string,
  statementId: string,
  body: { amountCents: number; askedOn: string; expectedVersion: string },
) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/fees/{statementId}/deposit', { ...feePath(requestId, statementId), body }),
  );

export const askEarlierUnpaidDeposit = (
  requestId: string,
  body: { amountCents: number; reason: string; askedOn: string; statementsAccepted: boolean; expectedVersion: string },
) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/fees/earlier-unpaid', { params: { path: { id: requestId } }, body }),
  );

export const waiveFee = (
  requestId: string,
  statementId: string,
  body: { ground: string; toCents: number; reason: string; expectedVersion: string },
) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/fees/{statementId}/waive', { ...feePath(requestId, statementId), body }),
  );

/** A request changed in answer to a deposit counts as a new one: answers the new request's id and number. */
export const logChangedRequest = (
  requestId: string,
  statementId: string,
  body: { description: string; receivedVia: string; expectedVersion: string; receivedAt?: string },
) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/fees/{statementId}/changed-request', {
      ...feePath(requestId, statementId),
      body,
    }),
  );

export const recordPayment = (requestId: string, body: RecordPaymentBody) =>
  unwrap(() => api.POST('/api/v1/release-requests/{id}/payments', { params: { path: { id: requestId } }, body }));

export const reversePayment = (requestId: string, paymentId: string, reason: string) =>
  unwrap(() =>
    api.POST('/api/v1/release-requests/{id}/payments/{paymentId}/reverse', {
      params: { path: { id: requestId, paymentId } },
      body: { reason },
    }),
  );

/** A month's payments of the agency's requests as a CSV for the finance office (release.read and records.export). */
export const paymentsFile = (year: number, month: number) => () =>
  api.POST('/api/v1/release/payments/export', { body: { year, month }, parseAs: 'blob' });

/** The agency's wording of each letter (admin.config). */
export const letterWordingQuery = () =>
  queryOptions({
    queryKey: releaseKeys.letterWording,
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/release/letter-wording', { signal })),
  });

/** The fingerprint is the wording's as it was read: one somebody changed since is refused, not written over. */
export const setLetterWording = (
  kind: string,
  body: { opening: string | null; closing: string | null; fingerprint: string },
) => unwrap(() => api.PUT('/api/v1/release/letter-wording/{kind}', { params: { path: { kind } }, body }));

/** The review is of the wording with this fingerprint, the one that was read; null only takes the mark off. */
export const markLetterWordingReviewed = (kind: string, reviewed: boolean, fingerprint: string | null) =>
  unwrap(() =>
    api.POST('/api/v1/release/letter-wording/{kind}/review', {
      params: { path: { kind } },
      body: { reviewed, fingerprint },
    }),
  );

// ----- Pseudonyms ----------------------------------------------------------------------------------------------------

export const recordPseudonym = (
  involvementId: string,
  body: { pseudonym: string; basis: string; formReceivedOn: string; basisCitation?: string },
) =>
  unwrap(() =>
    api.POST('/api/v1/involvements/{involvementId}/pseudonym', { params: { path: { involvementId } }, body }),
  );

export const recordDuty = (
  id: string,
  body: { duty: string; onDate: string; note?: string; expectedVersion: string },
) => unwrap(() => api.POST('/api/v1/pseudonyms/{id}/duties', { params: { path: { id } }, body }));

/**
 * Incidents a request may name, whose number, description, CFS or local number contain the term (POST
 * /incidents/search, so what is typed never travels in a URL). Needs incident.read; the picker shows only to holders.
 */
export const incidentSearchQuery = (term: string) =>
  queryOptions({
    queryKey: ['release', 'incident-search', term],
    queryFn: ({ signal }) =>
      unwrap(() => api.POST('/api/v1/incidents/search', { signal, body: { q: term, pageSize: 10 } })),
    // The picker's minimum (SearchComboBox minLength 2): a shorter term is never sent.
    enabled: term.length >= 2,
    staleTime: 30_000,
  });

export type IncidentResult = Schemas['IncidentDto'];
