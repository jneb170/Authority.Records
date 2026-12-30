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
  acceptance: (id: string) => ['interfaces', 'connection', id, 'acceptance'] as const,
  /** What came together and is accepted together (batches.ts). */
  batches: (id: string) => ['interfaces', 'connection', id, 'acceptance-batches'] as const,
  secondPerson: ['interfaces', 'second-person'] as const,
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

// What the connection accepts without a person, one rule per kind of incoming data (roadmap 1G.0 PR 22). Reading takes
// interface.read; setting, confirming and taking back take interface.activate. Each change sends the revision of the rule it
// was made on (`expectedRevision`), which is the rule's own and not the connection's version.
export type Acceptance = components['schemas']['InterfaceAcceptanceDto'];
export type AcceptanceRule = components['schemas']['InterfaceAcceptanceRuleDto'];
export type AcceptancePosition = AcceptanceRule['position'];

export const acceptanceQuery = (id: string) =>
  queryOptions({
    queryKey: interfaceKeys.acceptance(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/interfaces/connections/{id}/acceptance', { params: { path: { id } }, signal })),
  });

/** Sets a kind's rule. With a second person required, one that accepts more is answered `Proposed` and waits. */
export const setAcceptance = (
  id: string,
  kind: string,
  position: AcceptancePosition,
  expectedRevision: number,
  options?: Record<string, number>,
) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/acceptance/{kind}', {
      params: { path: { id, kind } },
      body: { position, expectedRevision, options: options ?? null },
    }),
  );

/** The second person's confirmation of what was proposed for a kind. */
export const confirmAcceptance = (id: string, kind: string, expectedRevision: number) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/acceptance/{kind}/confirm', {
      params: { path: { id, kind } },
      body: { expectedRevision },
    }),
  );

export const takeBackAcceptanceProposal = (id: string, kind: string, expectedRevision: number) =>
  unwrap(() =>
    api.DELETE('/api/v1/interfaces/connections/{id}/acceptance/{kind}/proposal', {
      params: { path: { id, kind }, query: { expectedRevision } },
    }),
  );

/** Sets the two limits a connection's acceptance stops itself at. A higher one is answered `Proposed` where a second person is required. */
export const setAcceptanceLimits = (
  id: string,
  hourlyLimit: number,
  overruledLimit: number,
  expectedRevision: number,
) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/acceptance/limits', {
      params: { path: { id } },
      body: { hourlyLimit, overruledLimit, expectedRevision },
    }),
  );

export const confirmAcceptanceLimits = (id: string, expectedRevision: number) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/acceptance/limits/confirm', {
      params: { path: { id } },
      body: { expectedRevision },
    }),
  );

export const takeBackAcceptanceLimits = (id: string, expectedRevision: number) =>
  unwrap(() =>
    api.DELETE('/api/v1/interfaces/connections/{id}/acceptance/limits/proposal', {
      params: { path: { id }, query: { expectedRevision } },
    }),
  );

/**
 * Sets how large a file, or anything else that comes at one time, may be before a person confirms its count. Any size or a larger
 * number is answered `Proposed` where a second person is required.
 */
export const setFileRule = (id: string, anySize: boolean, largestUnasked: number, expectedRevision: number) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/acceptance/files', {
      params: { path: { id } },
      body: { anySize, largestUnasked, expectedRevision },
    }),
  );

export const confirmFileRule = (id: string, expectedRevision: number) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/acceptance/files/confirm', {
      params: { path: { id } },
      body: { expectedRevision },
    }),
  );

export const takeBackFileRule = (id: string, expectedRevision: number) =>
  unwrap(() =>
    api.DELETE('/api/v1/interfaces/connections/{id}/acceptance/files/proposal', {
      params: { path: { id }, query: { expectedRevision } },
    }),
  );

/**
 * Starts a connection's acceptance again after a stop, with one of the stop's reasons. What the stop left is answered as one batch,
 * for a person to confirm its count or leave, or as null where it left nothing.
 */
export const resumeAcceptance = (id: string, reason: string) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/acceptance/resume', {
      params: { path: { id } },
      body: { reason },
    }),
  );

/** Puts away the note on what an upgrade changed for the rules it carried over. */
export const putAwayAcceptanceNote = (id: string) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/connections/{id}/acceptance/carried-over-note/put-away', {
      params: { path: { id } },
    }),
  );

/** After a change of a rule: the rules as answered, and the connection's history and version read again. */
export async function acceptanceChanged(queryClient: QueryClient, acceptance: Acceptance): Promise<void> {
  await queryClient.cancelQueries({ queryKey: interfaceKeys.acceptance(acceptance.connectionId), exact: true });
  queryClient.setQueryData(interfaceKeys.acceptance(acceptance.connectionId), acceptance);
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: interfaceKeys.detail(acceptance.connectionId), exact: true }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.history(acceptance.connectionId) }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.batches(acceptance.connectionId) }),
  ]);
}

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
    // Turned on again, what waited in the pause is a batch.
    queryClient.invalidateQueries({ queryKey: interfaceKeys.batches(connection.id) }),
  ]);
}

// The agency's requirement of a second person for its interfaces (the setting InterfaceSecondPersonActivates): read with
// interface.read. Whoever may change the setting proposes to end it, and another holder of interface.activate confirms.
export type SecondPerson = components['schemas']['InterfaceSecondPersonDto'];

export const secondPersonQuery = queryOptions({
  queryKey: interfaceKeys.secondPerson,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/interfaces/second-person', { signal })),
});

export const proposeSecondPersonEnd = () => unwrap(() => api.POST('/api/v1/interfaces/second-person/end'));

export const confirmSecondPersonEnd = (proposedAtUtc: string) =>
  unwrap(() => api.POST('/api/v1/interfaces/second-person/end/confirm', { body: { proposedAtUtc } }));

export const takeBackSecondPersonEnd = () => unwrap(() => api.DELETE('/api/v1/interfaces/second-person/end'));
