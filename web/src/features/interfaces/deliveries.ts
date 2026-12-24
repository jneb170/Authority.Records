// How sending stands on each connection over /api/v1/interfaces/deliveries (Modules.Records.UI/Api/InterfaceDeliveryApiEndpoints.cs,
// roadmap 1G.0 PR 12b): whether the other system answers, how many records wait and failed, and "send again" for one failure.
// Counts only: which records they are is another read, for who carries court orders out and reads the register of them.
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import { interfaceAlertQuery } from '../../api/interfaceAlert';
import type { components } from '../../api/schema.gen';
import { count, mostAtOnce } from './messages';

export type Deliveries = components['schemas']['InterfaceDeliveriesDto'];
export type Delivery = components['schemas']['InterfaceDeliveryDto'];
export type SendFailure = components['schemas']['InterfaceSendFailureDto'];

/** What a person asked to send again. */
export interface FailureOf {
  connectionId: string;
  connectionName: string;
  failure: SendFailure;
}

const deliveryKeys = {
  all: ['interface-deliveries'] as const,
  of: (connection: string | undefined) => ['interface-deliveries', connection ?? ''] as const,
};

export const deliveriesQuery = (connection: string | undefined) =>
  queryOptions({
    queryKey: deliveryKeys.of(connection),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/deliveries', {
          signal,
          params: { query: connection ? { connectionId: connection } : {} },
        }),
      ),
    placeholderData: keepPreviousData,
    // The worker changes these by the second, so a page opened again reads them again.
    refetchOnMount: 'always',
  });

export const sendFailuresAgain = ({ connectionId, failure }: FailureOf) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/send-again/failed', {
      params: { path: { id: connectionId } },
      body: { cause: failure.cause, reasonKey: failure.reasonKey },
    }),
  );

export async function deliveriesChanged(queryClient: QueryClient): Promise<void> {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: deliveryKeys.all }),
    queryClient.invalidateQueries({ queryKey: interfaceAlertQuery.queryKey }),
  ]);
}

export const recordCount = (n: number) => `${count(n)} ${n === 1 ? 'record' : 'records'}`;

/** "2 records are to be sent again. 1 more is left: send it once these are through." */
export function sentAgain(records: number, left: number): { title: string; text?: string } {
  if (records === 0)
    return { title: 'None of them was left to send again.', text: 'Someone else may have done it already.' };
  return {
    title: `${recordCount(records)} ${records === 1 ? 'is' : 'are'} to be sent again.`,
    text:
      left > 0
        ? `${count(left)} more ${left === 1 ? 'is' : 'are'} left: send ${left === 1 ? 'it' : 'them'} once these are through.`
        : 'Each is looked at as it is now, and what may not leave is held back.',
  };
}

/** Whether a person has to look at it. What a paused connection's other system did last is nobody's trouble until it is turned on. */
export const needsAttention = (d: Delivery) =>
  (d.problem !== null && d.status !== 'Paused') || d.late > 0 || d.failures.length > 0 || cannotSend(d);

/** A connection that is on and lacks what sending takes (PR 13): an approved address, a signing secret that is not over. */
export const cannotSend = (d: Delivery) => d.status === 'Live' && d.needs.length > 0;

export { mostAtOnce };
