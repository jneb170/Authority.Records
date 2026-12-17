// The citation as the owner of a NIBRS arrestee report (features/nibrs/arrestee/ArresteeNibrsSection.tsx; classic
// retirement B6): its report under the citation's detail key, so the citation's own save reads it again (the server
// fills DE 45 and 47 to 50 from the defendant and charges), the lists, and the changes (/citations/{id}/nibrs). Each
// is the server's to allow: the fields and the switches need citation.write and the citation's edit rules, a switch
// incident.read too, the state's answers nibrs.report.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { CurrentUser } from '../../auth/session';
import { hasPermission } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import type { ArresteeNibrsOwner } from '../nibrs/arrestee/ArresteeNibrsSection';
import { citationKeys } from './api';

export const citationNibrsKey = (id: string) => [...citationKeys.detail(id), 'nibrs'] as const;

export const citationNibrsQuery = (id: string) =>
  queryOptions({
    queryKey: citationNibrsKey(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/citations/{id}/nibrs', { signal, params: { path: { id } } })),
  });

/** The national lists, read once a session (the cache is cleared on every sign-in, sign-out and change of user). */
export const citationNibrsCodeListsQuery = () =>
  queryOptions({
    queryKey: ['citation-nibrs-code-lists'] as const,
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/citations/nibrs/code-lists', { signal })),
  });

const path = (id: string) => ({ params: { path: { id } } });

export function citationNibrsOwner(citationId: string, user: CurrentUser, enabled: () => boolean): ArresteeNibrsOwner {
  return {
    kind: 'Citation',
    recordId: citationId,
    report: citationNibrsQuery(citationId),
    codeLists: citationNibrsCodeListsQuery(),
    save: (details) => unwrap(() => api.PUT('/api/v1/citations/{id}/nibrs', { ...path(citationId), body: details })),
    setLink: (incidentId, reportAsArrestee) =>
      unwrap(() =>
        api.PUT('/api/v1/citations/{id}/nibrs/links/{incidentId}', {
          params: { path: { id: citationId, incidentId } },
          body: { reportAsArrestee },
        }),
      ),
    recordAcceptance: (body) =>
      unwrap(() => api.POST('/api/v1/citations/{id}/nibrs/acceptance', { ...path(citationId), body })),
    recordDeletion: (deletedOn) =>
      unwrap(() => api.POST('/api/v1/citations/{id}/nibrs/deletion', { ...path(citationId), body: { deletedOn } })),
    mayWrite: hasPermission(user, Permissions.citationWrite),
    enabled,
  };
}
