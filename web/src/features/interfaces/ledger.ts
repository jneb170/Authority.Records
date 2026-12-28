// What left the agency through the interface engine and what was held back (GET /api/v1/interfaces/ledger, interface.audit;
// Modules.Records.UI/Api/InterfaceReleaseApiEndpoints.cs, roadmap 1G.0 PR 14): its lines, its print, what one message said, and
// "send again" for one record or some days, with the records that wait or failed. The agency's monthly reports to the state stand among
// the lines (PR 16): read from the submissions themselves, and sent by a person, so by no connection. The server decides what each person is told: nothing
// here works out why a record is missing, for that could say that a court order is on it.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { recordCount, type Delivery } from './deliveries';

export type LedgerLine = components['schemas']['InterfaceLedgerEntryDto'];
export type LedgerOutcome = LedgerLine['outcome'];
export type WithheldReason = LedgerLine['reasons'][number]['reason'];
/** What a line says of a monthly report to the state; null on the line of a record. */
export type LineStateReport = NonNullable<LedgerLine['stateReport']>;
export type SentContent = components['schemas']['InterfaceSentContentDto'];
export type DeliveryRecord = components['schemas']['InterfaceDeliveryRecordDto'];
export type SentAgainstDue = components['schemas']['InterfaceSentAgainstDueDto'];
export type SentDifference = SentAgainstDue['records'][number];
export type DifferenceKind = SentDifference['difference'];
export type FailureCause = NonNullable<DeliveryRecord['cause']>;

/** Which lines are asked for, by the page and by its print. */
export interface LedgerChoices {
  /** Only the monthly reports to the state; undefined for every line. */
  source: 'StateReports' | undefined;
  connection: string | undefined;
  outcome: LedgerOutcome | undefined;
  reason: WithheldReason | undefined;
  from: string | undefined;
  to: string | undefined;
  sentBefore: boolean;
}

/** As InterfaceKindLabels.Of(InterfaceLedgerOutcome) and the print have them. */
export const outcomeLabels: Record<LedgerOutcome, string> = {
  Sent: 'Sent',
  Withheld: 'Held back',
  NotConfirmed: 'Not confirmed',
  Refused: 'Refused',
};

export const outcomeText: Record<LedgerOutcome, string> = {
  Sent: 'The other system said that it has it.',
  Withheld: 'It was not sent.',
  NotConfirmed: 'It was handed over, and the other system has not said that it has it. It may have it.',
  Refused: 'The other system did not take it.',
};

/** The reasons to choose from. A line's own words come from the server (InterfaceKindLabels). */
export const reasonLabels: Record<WithheldReason, string> = {
  AboutAChild: 'About a child',
  AgeNotKnown: 'No date of birth',
  NamesAnotherChild: 'Names a child',
  ChildVictim: 'Names a child who is a victim',
  ProtectedVictim: 'Names a victim known by a pseudonym',
  RestrictedByAgency: 'Marked sensitive or internal',
  NotApproved: 'Not approved yet',
  NotCarried: 'Not a kind of record the connection carries',
  Deleted: 'Deleted',
  SealedByOrder: 'Sealed by a court',
  HeldForCourtOrder: 'A court order is taking it away',
  UnderNondisclosure: 'Under an order of nondisclosure',
};

const ledgerKeys = {
  all: ['interface-ledger'] as const,
  list: (c: LedgerChoices, page: number, size: number) => ['interface-ledger', c, page, size] as const,
  content: (line: string) => ['interface-sent-content', line] as const,
  againstDue: (connection: string, from: string, to: string) =>
    ['interface-sent-against-due', connection, from, to] as const,
  records: (p: DeliveryRecordsParams) => ['interface-deliveries', 'records', p] as const,
};

export const ledgerQuery = (c: LedgerChoices, page: number, size: number) =>
  queryOptions({
    queryKey: ledgerKeys.list(c, page, size),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/ledger', {
          signal,
          params: {
            query: {
              page,
              pageSize: size,
              ...(c.source && { source: c.source }),
              ...(c.connection && { connectionId: c.connection }),
              ...(c.outcome && { outcome: c.outcome }),
              ...(c.reason && { reason: c.reason }),
              ...(c.from && { from: c.from }),
              ...(c.to && { to: c.to }),
              ...(c.sentBefore && { sentBefore: true }),
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
    // The worker adds to it by the second, so a page opened again reads it again.
    refetchOnMount: 'always',
  });

/** The print of every line that is asked for; `recipient` is who the copy is for, if said. */
export const printLedger = (c: LedgerChoices, recipient: string | null) => () =>
  api.POST('/api/v1/interfaces/ledger/print', {
    body: {
      source: c.source ?? null,
      connectionId: c.connection ?? null,
      outcome: c.outcome ?? null,
      reason: c.reason ?? null,
      from: c.from ?? null,
      to: c.to ?? null,
      sentBefore: c.sentBefore,
      recipient,
    },
    parseAs: 'blob',
  });

/** What a message said. Dropped as soon as it is hidden: another look is another opening, recorded again. */
export const sentContentQuery = (line: { id: string; recordType: string; recordId: string }) =>
  queryOptions({
    queryKey: ledgerKeys.content(line.id),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/ledger/{entryId}/content', {
          signal,
          params: { path: { entryId: line.id }, query: { recordType: line.recordType, recordId: line.recordId } },
        }),
      ),
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
    refetchOnWindowFocus: false,
  });

export interface DeliveryRecordsParams {
  connection: string;
  view: 'Failed' | 'Waiting';
  cause: FailureCause | undefined;
  reason: string | undefined;
  page: number;
  size: number;
}

/** Under deliveriesChanged's key, so what is sent again is read again in both places. */
export const deliveryRecordsQuery = (p: DeliveryRecordsParams) =>
  queryOptions({
    queryKey: ledgerKeys.records(p),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/deliveries/records', {
          signal,
          params: {
            path: { id: p.connection },
            query: {
              view: p.view,
              page: p.page,
              pageSize: p.size,
              ...(p.cause && { cause: p.cause }),
              ...(p.reason && { reasonKey: p.reason }),
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
    refetchOnMount: 'always',
  });

/** What a connection was sent over some days against what its live rule sends now. Each look is recorded, so it is read when asked for. */
export const sentAgainstDueQuery = (connection: string, from: string, to: string) =>
  queryOptions({
    queryKey: ledgerKeys.againstDue(connection, from, to),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/sent-against-due', {
          signal,
          params: { path: { id: connection }, query: { from, to } },
        }),
      ),
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
    refetchOnWindowFocus: false,
  });

export const sendRecordAgain = (connection: string, recordType: string, recordId: string) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/send-again/record', {
      params: { path: { id: connection } },
      body: { recordType, recordId },
    }),
  );

/** The most days one request looks at again (GetWouldBeSentValidator.MaxDays). */
export const sendAgainMostDays = 31;

export const sendPeriodAgain = (connection: string, from: string, to: string, alsoWhatTheyHave: boolean) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/send-again/period', {
      params: { path: { id: connection } },
      body: { from, to, alsoWhatTheyHave },
    }),
  );

/** What to say once some days are looked at again. */
export const periodSentAgain = (records: number): { title: string; text: string } =>
  records === 0
    ? {
        title: 'No arrest of these days was left to send again.',
        text: 'One that a court sealed or that is held for an order is never counted.',
      }
    : {
        title: `${recordCount(records)} of these days ${records === 1 ? 'is' : 'are'} looked at again.`,
        text: 'Each is taken as it is now, and what may not leave is held back. One that a court sealed or that is held for an order is never counted.',
      };

/** The title once a record is sent again. It says nothing of what became of the record, and that it went only where something can go. */
export const recordAgainTitle = (recordNumber: string | null, allHeldUp: boolean) =>
  allHeldUp ? `${recordNumber} is to be sent again later` : `${recordNumber} is sent again`;

export const recordAgainText = (allHeldUp: boolean) =>
  allHeldUp
    ? 'Nothing is sent to any system now, until the check that each start of the server makes has ended well. It is looked at again then, as it is then. What becomes of it shows on the page of what was sent.'
    : 'It is looked at again as it is now. What becomes of it shows on the page of what was sent.';

/** Why no record can be sent again on a connection, or null. The server tells of none that is retired or that no rule sends on. */
export const whyNotSentAgain = (delivery: Delivery | undefined, isRetired: boolean | undefined): string | null =>
  delivery
    ? delivery.sendAgainRefusal
    : isRetired
      ? 'The connection is retired, so nothing is sent on it any more.'
      : isRetired === undefined
        ? 'The connection is retired, or no live rule sends records on it.'
        : 'No live rule sends records on this connection.';
