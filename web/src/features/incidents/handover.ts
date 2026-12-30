// Values the start-a-report screen could not save, handed to the editor of the report it created
// (Documents/specs/web-incidents.md, "Start a report"). They live in the query cache under their own root, never under
// incidentKeys (whose invalidations would touch them) and never in router history state or browser storage (which the
// browser keeps): the cache is in memory and cleared on every sign-in, sign-out and change of user
// (auth/session.ts, main.tsx). The editor takes them once.
import type { QueryClient } from '@tanstack/react-query';
import type { StagedCharge } from './offenses';
import type { IncidentFormValues } from './incidentForm';

export interface IncidentHandover {
  /** The form values the server did not take: shown in the editor as unsaved changes. */
  values: Pick<
    IncidentFormValues,
    'occurredOn' | 'occurredOnChoice' | 'occurredTo' | 'occurredToChoice' | 'locationId'
  >;
  /** Charges to add with the next save. */
  charges: StagedCharge[];
  /** Why they were not saved. */
  problem: unknown;
}

const key = (incidentId: string) => ['incident-handover', incidentId] as const;

export function handOver(queryClient: QueryClient, incidentId: string, handover: IncidentHandover) {
  queryClient.setQueryData(key(incidentId), handover);
}

/** The values handed over for this report, if any; removes them, so they are applied once. */
export function takeHandover(queryClient: QueryClient, incidentId: string): IncidentHandover | undefined {
  const handover = queryClient.getQueryData<IncidentHandover>(key(incidentId));
  if (handover) queryClient.removeQueries({ queryKey: key(incidentId), exact: true });
  return handover;
}
