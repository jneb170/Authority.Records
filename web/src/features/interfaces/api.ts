// The interface engine's connections over /api/v1/interfaces (Modules.Records.UI/Api/InterfaceApiEndpoints.cs, roadmap 1G.0):
// the connectors in this release, the agency's connections, one connection with its history and its mappings' versions,
// the traffic of each in counts, and the changes to one. Reading takes interface.read, making and changing
// interface.configure, turning on, pausing and retiring interface.activate; the server refuses the rest. A change sends the
// version it was made on (`expectedVersion`) and answers the connection as it now stands.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type Connector = components['schemas']['InterfaceConnectorDto'];
export type ConnectionSummary = components['schemas']['InterfaceConnectionSummaryDto'];
export type Connection = components['schemas']['InterfaceConnectionDto'];
export type Agreement = components['schemas']['InterfaceAgreementDto'];
export type AgreementRequest = components['schemas']['RecordInterfaceAgreementRequest'];
export type ConnectionChange = components['schemas']['InterfaceConnectionChangeDto'];
export type ConnectionActivity = components['schemas']['InterfaceConnectionActivityDto'];
export type MappingVersion = components['schemas']['InterfaceMappingSummaryDto'];
export type ConnectionStatus = Connection['status'];
export type Direction = Connector['direction'];
export type SystemKind = Connector['systemKind'];
export type DestinationKind = Agreement['destinationKind'];

export const interfaceKeys = {
  all: ['interfaces'] as const,
  connectors: ['interfaces', 'connectors'] as const,
  activity: ['interfaces', 'activity'] as const,
  lists: ['interfaces', 'connections'] as const,
  list: (retired: boolean) => ['interfaces', 'connections', { retired }] as const,
  detail: (id: string) => ['interfaces', 'connection', id] as const,
  history: (id: string) => ['interfaces', 'connection', id, 'history'] as const,
  mappings: (id: string) => ['interfaces', 'connection', id, 'mappings'] as const,
};

export const connectorsQuery = queryOptions({
  queryKey: interfaceKeys.connectors,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/interfaces/connectors', { signal })),
});

export const activityQuery = queryOptions({
  queryKey: interfaceKeys.activity,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/interfaces/activity', { signal })),
});

export const connectionsQuery = (retired: boolean) =>
  queryOptions({
    queryKey: interfaceKeys.list(retired),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections', { params: { query: { includeRetired: retired } }, signal }),
      ),
  });

export const connectionQuery = (id: string) =>
  queryOptions({
    queryKey: interfaceKeys.detail(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/interfaces/connections/{id}', { params: { path: { id } }, signal })),
  });

export const historyQuery = (id: string) =>
  queryOptions({
    queryKey: interfaceKeys.history(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/interfaces/connections/{id}/history', { params: { path: { id } }, signal })),
  });

export const mappingsQuery = (id: string) =>
  queryOptions({
    queryKey: interfaceKeys.mappings(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/interfaces/connections/{id}/mappings', { params: { path: { id } }, signal })),
  });

export const createConnection = (connectorKey: string, name: string) =>
  unwrap(() => api.POST('/api/v1/interfaces/connections', { body: { connectorKey, name } }));

export const renameConnection = (id: string, name: string, expectedVersion: number) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/name', { params: { path: { id } }, body: { name, expectedVersion } }),
  );

/** "Accept incoming data automatically" (D17). Takes interface.activate, as turning the connection on does. */
export const setAutomaticAcceptance = (id: string, on: boolean, expectedVersion: number) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/automatic-acceptance', {
      params: { path: { id } },
      body: { on, expectedVersion },
    }),
  );

export const recordAgreement = (id: string, body: AgreementRequest) =>
  unwrap(() => api.PUT('/api/v1/interfaces/connections/{id}/agreement', { params: { path: { id } }, body }));

/** The changes of status, by the route each takes. */
export type StatusChange = 'start-testing' | 'activate' | 'pause' | 'retire';

export function changeStatus(id: string, change: StatusChange, expectedVersion: number): Promise<Connection> {
  const init = { params: { path: { id } }, body: { expectedVersion } };
  switch (change) {
    case 'start-testing':
      return unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/start-testing', init));
    case 'activate':
      return unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/activate', init));
    case 'pause':
      return unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/pause', init));
    case 'retire':
      return unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/retire', init));
  }
}

/** After a change: the connection as it was answered, and everything a change touches read again. */
export async function connectionChanged(queryClient: QueryClient, connection: Connection): Promise<void> {
  // A read already on its way (coming back to the window starts one) may hold the connection as it was: it must not land on
  // top of the answer.
  await queryClient.cancelQueries({ queryKey: interfaceKeys.detail(connection.id), exact: true });
  queryClient.setQueryData(interfaceKeys.detail(connection.id), connection);
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: interfaceKeys.lists }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.activity }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.history(connection.id) }),
  ]);
}
