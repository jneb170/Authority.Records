// What the new-arrest screen tells the record it opens, through the query cache (never the URL): that the arrest was
// just created, which asked-for incidents the create did not link, and, when the follow-up save failed, the arrest
// type and charges, or where the person went, that are not saved yet, with the server's answer. The record takes it once.
import type { QueryClient } from '@tanstack/react-query';
import type { ChargeLine } from './chargeLines';
import type { UnsavedCustody } from './custodyForm';
import type { IncidentRef } from './links';

export interface CreatedHandover {
  recordNumber: number;
  /** Incidents asked for that the create did not link (not found in the agency). */
  dropped: IncidentRef[];
  /** The incident the arrest was started from, to lead back to. */
  from?: { id: string; label: string } | undefined;
  /** When the type and charges could not be saved after the create: what to stage again, and why. */
  unsaved?: { arrestTypeId: string; charges: ChargeLine[]; problem: unknown } | undefined;
  /** When where the person went could not be saved after the create: the custody section opens with it, and why. */
  unsavedCustody?: UnsavedCustody | undefined;
}

const key = (id: string) => ['arrests', 'handover', id] as const;

export function handOver(client: QueryClient, id: string, h: CreatedHandover) {
  client.setQueryData(key(id), h);
}

/** The hand-over for this arrest, if the create screen just left one. Read only: render may run twice. */
export const peekHandover = (client: QueryClient, id: string) => client.getQueryData<CreatedHandover>(key(id));

/** Removed once the record has taken it, so a reload or a later visit does not see it again. */
export const dropHandover = (client: QueryClient, id: string) =>
  client.removeQueries({ queryKey: key(id), exact: true });
