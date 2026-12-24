// The keys a connection's system calls in with, over /api/v1/interfaces/connections/{id}/keys (roadmap 1G.0 PR 11; the keys
// themselves are PR 3's). Reading takes interface.read; making, replacing and revoking one interface.keys. The answer that
// makes a key is the only one that ever holds it whole: it goes to the page that asked and into no cache.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { formatDate } from '../admin/dates';
import { interfaceKeys, type Connection, type ConnectionStatus } from './api';
import { inTestMode } from './labels';

export type ConnectionKeys = components['schemas']['InterfaceKeysDto'];
export type ConnectionKey = components['schemas']['InterfaceKeyDto'];
export type MadeKey = components['schemas']['InterfaceKeyMadeDto'];
export type KeyMode = components['schemas']['InterfaceKeyMode'];

/** NorthlineCadConnector.ConnectorKey: its other end is the practice dispatch system on this server, which is handed its keys. */
export const practiceDispatch = 'northline-cad';

/** InterfaceKeyNetworks.Max. */
export const networksMax = 20;

export const keyModeLabels: Record<KeyMode, string> = { Test: 'Test', Live: 'Live' };

const keysKey = (connectionId: string) => [...interfaceKeys.detail(connectionId), 'keys'] as const;

export const connectionKeysQuery = (connectionId: string) =>
  queryOptions({
    queryKey: keysKey(connectionId),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/keys', { params: { path: { id: connectionId } }, signal }),
      ),
  });

export const makeKey = (connectionId: string, mode: KeyMode, networks: string[]) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/keys', {
      params: { path: { id: connectionId } },
      body: { mode, networks },
    }),
  );

export const replaceKey = (connectionId: string, keyId: string, networks: string[]) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/keys/{keyId}/replace', {
      params: { path: { id: connectionId, keyId } },
      body: { networks },
    }),
  );

export const revokeKey = (connectionId: string, keyId: string) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/keys/{keyId}/revoke', {
      params: { path: { id: connectionId, keyId } },
    }),
  );

/**
 * After a key was made or stopped: the keys, the connections' notices and this connection's history are read again, and the
 * connection itself, whose version every change to its keys moves on: the next change on its own page states it.
 */
export const keysChanged = (queryClient: QueryClient, connectionId: string) =>
  Promise.all([
    queryClient.invalidateQueries({ queryKey: interfaceKeys.detail(connectionId), exact: true }),
    queryClient.invalidateQueries({ queryKey: keysKey(connectionId) }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.activity }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.history(connectionId) }),
  ]);

/** The network ranges as typed, one a line (or parted by commas or spaces). The server checks each. */
export const typedNetworks = (text: string) => text.split(/[\s,;]+/).filter(Boolean);

/** A key by what tells it from another, never the key: "ar_live_0123456789abcdef, ending 9f3a". */
export const keyName = (key: ConnectionKey) =>
  `${key.mode === 'Live' ? 'ar_live_' : 'ar_test_'}${key.identifier}, ending ${key.lastFour}`;

/** The connection's key of a mode, or the one it will be: it works or waits for its connection, and none has taken its place. */
export const currentKey = (keys: ConnectionKeys, mode: KeyMode) =>
  keys.keys.find((k) => k.mode === mode && (k.state === 'Working' || k.state === 'WaitingForConnection'));

/** A key of a mode that was replaced and still lets calls in: where its successor was revoked, the only one that does. */
export const replacedKey = (keys: ConnectionKeys, mode: KeyMode) =>
  keys.keys.find((k) => k.mode === mode && k.state === 'WorkingUntilReplaced' && k.works);

/**
 * What becomes of the old key when it is replaced, as InterfaceConnection.ReplaceKey does it: no third key ever works. The
 * old one keeps its time, and one replaced before it that still had some stops; but where the old one was never used, it is
 * the one that stops, and the one before it, which the other system still calls with, keeps its time.
 */
export function onReplacing(keys: ConnectionKeys, old: ConnectionKey, other: string) {
  const earlier = keys.keys.some(
    (k) =>
      k.id !== old.id && k.mode === old.mode && (k.state === 'WorkingUntilReplaced' || k.state === 'ReplacedWaiting'),
  );
  if (earlier && !old.lastUsedUtc)
    return 'The old key was never used, so it stops now. The one before it keeps working for the time it was given.';
  return (
    `The old key keeps working for the time your agency’s settings give, so that ${other} can change to the new one ` +
    `without a break. If somebody may have seen it, revoke it as well.` +
    (earlier ? ' The one before it stops now.' : '')
  );
}

/** Which key the other system needs now: a test one until the connection is on, then a live one. */
export const neededMode = (status: ConnectionStatus): KeyMode => (inTestMode(status) ? 'Test' : 'Live');

/** What the other system sends us with its key, by name. */
export const sentBack = (connection: Pick<Connection, 'connector'>) =>
  (connection.connector?.messageTypes ?? [])
    .filter((t) => t.direction !== 'Outbound')
    .map((t) => t.name.toLowerCase())
    .join(', ');

/** Where the keys stand, for the set-up step. */
export function keyStep(
  connection: Connection,
  keys: ConnectionKeys,
  dateOf: (utc: string) => string,
): { isDone: boolean; details: string[] } {
  if (connection.connector?.canGoLive === false)
    return { isDone: false, details: ['This server allows no real traffic with other systems, so none can be made'] };
  if (connection.connector?.needsKey === false && keys.keys.length === 0)
    return {
      isDone: false,
      details: [`Only so that they can send back: ${sentBack(connection)}. Nothing you send waits for it.`],
    };
  const line = (mode: KeyMode, none: string) => {
    const key = currentKey(keys, mode);
    if (key)
      return `${keyModeLabels[mode]} key ending ${key.lastFour}, good until ${formatDate(dateOf(key.expiresUtc))}`;
    const old = replacedKey(keys, mode);
    return old
      ? `Only the replaced ${mode === 'Live' ? 'live' : 'test'} key ending ${old.lastFour} still works, until ${formatDate(dateOf(old.stopsUtc ?? old.expiresUtc))}`
      : none;
  };
  const isDone = currentKey(keys, neededMode(connection.status)) !== undefined;
  return inTestMode(connection.status)
    ? {
        isDone,
        details: [
          line('Test', 'No test key yet: they need one to send test messages'),
          line('Live', 'No live key yet: they need one from the day you turn it on'),
        ],
      }
    : { isDone, details: [line('Live', 'No live key: nothing they send is let in')] };
}
