// The arrest as a narrative owner (components/NarrativesSection.tsx): its list and add routes
// (/arrests/{id}/narratives), who may write (arrest.write with records.write or records.delete, as
// IncidentNarrativeGuard's EnsureMayWriteOwnerRecordAsync checks), and whether the arrest is in edit mode in a status
// whose narratives may change (Draft or Open: the server refuses once it is closed, archived, void or deleted).
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { NarrativeOwner } from '../../components/NarrativesSection';
import { narrativeKindValues } from '../../components/NarrativeKind';
import { addArrestNarrative, arrestNarrativesQuery, unlessDeleted } from './api';

export interface ArrestNarrativeState {
  /** Add, edit and delete are offered: the user is editing the arrest (its lock held) in a status that allows it. */
  isEditing: boolean;
  /**
   * The arrest offers Modify, or this user has been editing it on this visit. Without either, the card neither offers
   * narrative changes nor says "Press Modify", which the screen would not offer. With the second, text typed into a
   * narrative stays even once the arrest is closed (an Add then shows the server's refusal, the text still there).
   */
  mayChange: boolean;
  /** The arrest lock's noteActivity. */
  onActivity: () => void;
}

export function arrestNarrativeOwner(
  arrestId: string,
  user: CurrentUser,
  queryClient: QueryClient,
  { isEditing, mayChange, onActivity }: ArrestNarrativeState,
): NarrativeOwner {
  const writes = mayChange && hasPermission(user, Permissions.arrestWrite);
  const list = arrestNarrativesQuery(arrestId);
  const read = list.queryFn;
  return {
    // Once the arrest is deleted here, its narratives are not read again (each read would answer 404). The shared
    // card sets the query's `enabled` itself, so the gate is in the read (api.ts, unlessDeleted).
    list: queryOptions({
      ...list,
      queryFn: (context) =>
        unlessDeleted(queryClient, arrestId)() && read
          ? read(context)
          : Promise.resolve(queryClient.getQueryData(list.queryKey) ?? []),
    }),
    add: (title, content, kindId) => addArrestNarrative(arrestId, title, content, kindId),
    startKind: narrativeKindValues.arrestNarrative,
    // They go with the filings of its report's case, which say what the prosecutor has not received.
    alsoInvalidates: [['cases', 'detail']],
    mayWrite: writes && hasPermission(user, Permissions.recordsWrite),
    mayDelete: writes && hasPermission(user, Permissions.recordsDelete),
    isEditing,
    onActivity,
    noun: 'arrest',
  };
}
