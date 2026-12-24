// How a connection calls its other system, over /api/v1/interfaces/connections/{id}/sending and /check (roadmap 1G.0 PR 13;
// Modules.Records.UI/Api/InterfaceSendingApiEndpoints.cs): the address the platform operator approved, the secret its messages are
// signed with, and "check the connection". Reading takes interface.read, storing the secret interface.keys, checking
// interface.configure. The secret goes one way: it is in no answer, and this module keeps it in no cache.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { formatDate } from '../admin/dates';
import { interfaceKeys, type Connection } from './api';
import { deliveriesChanged } from './deliveries';
import { hasEnded } from './labels';

export type Sending = components['schemas']['InterfaceSendingDto'];
export type CheckAnswer = components['schemas']['InterfaceCheckDto'];

/** InterfaceSigningSecret.MinLength and MaxLength. */
export const secretLength = { min: 32, max: 256 };

const sendingKey = (connectionId: string) => [...interfaceKeys.detail(connectionId), 'sending'] as const;

export const sendingQuery = (connectionId: string) =>
  queryOptions({
    queryKey: sendingKey(connectionId),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/sending', { params: { path: { id: connectionId } }, signal }),
      ),
  });

export const storeSecret = (connectionId: string, secret: string) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/sending/secret', {
      params: { path: { id: connectionId } },
      body: { secret },
    }),
  );

export const checkConnection = (connectionId: string) =>
  unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/check', { params: { path: { id: connectionId } } }));

/**
 * After a secret was stored or the other system answered: what the connection needs before it goes live, its version, its
 * notices and its history are read again, and how sending on it stands, since what waited goes at once.
 */
export const sendingChanged = (queryClient: QueryClient, connectionId: string) =>
  Promise.all([
    queryClient.invalidateQueries({ queryKey: interfaceKeys.detail(connectionId), exact: true }),
    queryClient.invalidateQueries({ queryKey: sendingKey(connectionId) }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.activity }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.history(connectionId) }),
    deliveriesChanged(queryClient),
  ]);

/** Whether what a connection sends is signed with a secret the other party gives (InterfaceConnectorDescriptor.SignsRequests). */
export const signs = (connection: Connection) => connection.connector?.signsRequests === true;

/** "Stored Dec 1, 2026 by Ada Admin, good until Dec 1, 2027." Nothing of the secret itself: nobody can read it again. */
export function secretLine(sending: Sending, dateOf: (utc: string) => string): string {
  if (!sending.hasSecret || !sending.secretStoredUtc || !sending.secretEndsUtc) return 'None stored yet';
  const ends = formatDate(dateOf(sending.secretEndsUtc));
  return (
    `Stored ${formatDate(dateOf(sending.secretStoredUtc))} by ${sending.secretStoredBy ?? 'a former user'}, ` +
    (hasEnded(sending.secretEndsUtc) ? `expired ${ends}` : `good until ${ends}`)
  );
}

/** Where the connection stands with what sending takes, for its set-up step. */
export function sendingStep(
  connection: Connection,
  sending: Sending,
  dateOf: (utc: string) => string,
): { isDone: boolean; details: string[] } {
  if (sending.needs.length === 0)
    return { isDone: true, details: [`Signing secret: ${lowerFirst(secretLine(sending, dateOf))}`] };
  return {
    isDone: false,
    details: [
      `Still needed: ${sending.needs.join('; ')}`,
      connection.connector?.canGoLive === false
        ? 'This server allows no real traffic with other systems, so no secret can be stored'
        : 'See “How records are sent” below',
    ],
  };
}

const lowerFirst = (text: string) => text.charAt(0).toLowerCase() + text.slice(1);
