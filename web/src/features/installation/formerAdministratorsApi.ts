// The narrative templates former jurisdiction administrators left (roadmap 3.11, D32;
// Modules.Records.UI/Api/InstallationApiEndpoints.cs), for Super: who, and how many. Never a template's name or text.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type FormerAdministrator = components['schemas']['FormerAdministratorTemplatesDto'];

/** Read again whenever the page opens: a role may have been taken away on the Jurisdictions page a moment ago. */
export const formerAdministratorsQuery = queryOptions({
  queryKey: ['installation', 'former-administrators', 'narrative-templates'],
  queryFn: ({ signal }) =>
    unwrap(() => api.GET('/api/v1/installation/former-administrators/narrative-templates', { signal })),
  staleTime: 0,
});

export const deleteFormerAdministratorTemplates = (userId: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/installation/former-administrators/{userId}/narrative-templates', {
      params: { path: { userId } },
    }),
  );
