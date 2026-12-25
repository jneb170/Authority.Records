// The interface screens' URLs: a bad value is dropped, never refused.
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { isCalendarDate } from '../admin/dates';
import { outcomeLabels, reasonLabels, type FailureCause, type LedgerOutcome, type WithheldReason } from './ledger';
import { heldCauses, type HeldCause, type MessageView, type Outcome } from './messages';

/** The list of connections: whether retired ones are listed too. */
export const interfacesSearch = z.object({ retired: z.literal(true).optional().catch(undefined) });

/** The pages that match a connection's fields and codes: the mapping version, or the message type; anything else is dropped. */
export const matchSearch = z.object({
  type: z
    .string()
    .regex(/^[a-z0-9-]{1,64}\/\d{1,4}$/)
    .optional()
    .catch(undefined),
  mapping: z.guid().optional().catch(undefined),
});

const page = z.number().int().min(1).optional().catch(undefined);
const size = z
  .number()
  .refine((n) => (pageSizes as readonly number[]).includes(n))
  .optional()
  .catch(undefined);
const reasonKey = z
  .string()
  .regex(/^[0-9a-f]{16}$/)
  .optional()
  .catch(undefined);

const day = z
  .string()
  .regex(/^\d{4}-\d{2}-\d{2}$/)
  // A year being typed (0002, 0020) is no day to ask for.
  .refine((d) => isCalendarDate(d) && d >= '1900-01-01')
  .optional()
  .catch(undefined);

/** The message monitor: codes, ids and a day, never anything a message carries. `item`: the message that is open. */
export const messagesSearch = z.object({
  connection: z.guid().optional().catch(undefined),
  view: z
    .enum(['Waiting', 'Done', 'All'] satisfies MessageView[])
    .optional()
    .catch(undefined),
  /** One of the causes on show, by what the API calls it. */
  outcome: z
    .enum(['Held', 'Failed'] satisfies Outcome[])
    .optional()
    .catch(undefined),
  cause: z
    .enum(heldCauses as [HeldCause, ...HeldCause[]])
    .optional()
    .catch(undefined),
  reason: reasonKey,
  day,
  page,
  size,
  item: z.guid().optional().catch(undefined),
});
export type MessagesSearch = z.infer<typeof messagesSearch>;

/** A connection's messages by day: the days, both or neither, and whether one day is shown by the hour. */
export const trafficSearch = z.object({ from: day, to: day, hours: z.literal(true).optional().catch(undefined) });
export type TrafficSearch = z.infer<typeof trafficSearch>;

/** What a connection was sent against what is due (PR 15b): the days, both or neither. */
export const sentAgainstDueSearch = z.object({ from: day, to: day });
export type SentAgainstDueSearch = z.infer<typeof sentAgainstDueSearch>;

const keysOf = <K extends string>(labels: Record<K, unknown>) => Object.keys(labels) as [K, ...K[]];

/** What was sent and held back (PR 14): codes, ids and days, never a record's number. `item`: the line that is open. */
export const ledgerSearch = z.object({
  /** Only the monthly reports to the state (PR 16): no connection, no reason and nothing held back is theirs. */
  source: z.literal('StateReports').optional().catch(undefined),
  connection: z.guid().optional().catch(undefined),
  outcome: z.enum(keysOf<LedgerOutcome>(outcomeLabels)).optional().catch(undefined),
  reason: z.enum(keysOf<WithheldReason>(reasonLabels)).optional().catch(undefined),
  from: day,
  to: day,
  /** Only what was held back after something about it went. */
  before: z.literal(true).optional().catch(undefined),
  page,
  size,
  item: z.guid().optional().catch(undefined),
});
export type LedgerSearch = z.infer<typeof ledgerSearch>;

/** A connection's records that could not be sent, or wait (PR 14): one cause of the failed ones, as the monitor names it. */
export const deliveryRecordsSearch = z.object({
  view: z.literal('Waiting').optional().catch(undefined),
  cause: z
    .enum([
      'NoAnswer',
      'TimedOut',
      'ServerError',
      'CredentialRefused',
      'SlowDown',
      'RecordRefused',
      'OurError',
    ] satisfies FailureCause[])
    .optional()
    .catch(undefined),
  reason: reasonKey,
  page,
  size,
});
export type DeliveryRecordsSearch = z.infer<typeof deliveryRecordsSearch>;
