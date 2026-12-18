// The arrest as the owner of a NIBRS arrestee report (features/nibrs/arrestee/ArresteeNibrsSection.tsx; classic
// retirement B11, which brought the classic ArrestNibrsSection here): its report under the arrest's detail key, so the
// arrest's own save reads it again (the server fills DE 43, 45 and 47 to 50 from the arrestee and charges), the lists,
// and the changes (/arrests/{id}/nibrs). Each is the server's to allow: the fields and the switches need arrest.write
// and the arrest's edit rules, a switch incident.read too. The state's answers go to the record holding the report
// (nibrs/arrestee/reportStatusApi.ts).
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { ArresteeNibrsOwner } from '../nibrs/arrestee/ArresteeNibrsSection';
import { arrestKeys } from './api';

export const arrestNibrsKey = (id: string) => [...arrestKeys.detail(id), 'nibrs'] as const;

export const arrestNibrsQuery = (id: string) =>
  queryOptions({
    queryKey: arrestNibrsKey(id),
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/arrests/{id}/nibrs', { signal, params: { path: { id } } })),
  });

/** The national lists, read once a session (the cache is cleared on every sign-in, sign-out and change of user). */
export const arrestNibrsCodeListsQuery = () =>
  queryOptions({
    queryKey: ['arrest-nibrs-code-lists'] as const,
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/arrests/nibrs/code-lists', { signal })),
  });

const path = (id: string) => ({ params: { path: { id } } });

/**
 * `editable`: the arrest can be edited at all (an editable status, no review pending), so the section's "change while
 * the arrest is edited" is never said of a closed one, whose NIBRS data the server does not change.
 */
export function arrestNibrsOwner(
  arrestId: string,
  user: CurrentUser,
  enabled: () => boolean,
  editable = true,
): ArresteeNibrsOwner {
  return {
    kind: 'Arrest',
    recordId: arrestId,
    report: arrestNibrsQuery(arrestId),
    codeLists: arrestNibrsCodeListsQuery(),
    save: (details) => unwrap(() => api.PUT('/api/v1/arrests/{id}/nibrs', { ...path(arrestId), body: details })),
    setLink: (incidentId, reportAsArrestee) =>
      unwrap(() =>
        api.PUT('/api/v1/arrests/{id}/nibrs/links/{incidentId}', {
          params: { path: { id: arrestId, incidentId } },
          body: { reportAsArrestee },
        }),
      ),
    mayWrite: hasPermission(user, Permissions.arrestWrite) && editable,
    enabled,
  };
}
