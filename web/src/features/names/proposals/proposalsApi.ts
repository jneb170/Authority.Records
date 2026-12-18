// A name's proposed updates over /api/v1 (Modules.Records.UI/Api/NameProfileApiEndpoints.cs): details another entry
// held for this person (automatic linking opened this record instead of a new one), waiting to be copied into the
// record and saved, or dismissed. A proposed SSN comes masked (***-**-1234), as every name answer carries the name's
// own; the save takes its number on the server through the proposal's id (UpdateNameRequest's
// socialSecurityNumberProposalId), so the full number never reaches this screen.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import type { components } from '../../../api/schema.gen';

export type NameProposedUpdate = components['schemas']['NameProposedUpdateDto'];
export type NameProposedValues = components['schemas']['NameProposedValues'];

/** Under `names`, so every change to the name (`nameKeys.all`) reads them again too. */
export const nameProposalsKey = (nameId: string) => ['names', 'proposed-updates', nameId] as const;

/** The proposals waiting on the name (and on any name merged into it), oldest first; name.read. */
export const nameProposalsQuery = (nameId: string) =>
  queryOptions({
    queryKey: nameProposalsKey(nameId),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/names/{id}/proposed-updates', { signal, params: { path: { id: nameId } } })),
  });

/**
 * Closes a proposal (name.write). Applied: its details were saved through the name's save, under the name's lock,
 * which the server checks the caller still holds. Dismissed: the record is left as it is; no lock is needed.
 */
export const resolveProposal = (proposalId: string, applied: boolean) =>
  unwrap(() =>
    api.POST('/api/v1/name-proposed-updates/{proposalId}/resolve', {
      params: { path: { proposalId } },
      body: { applied },
    }),
  );
