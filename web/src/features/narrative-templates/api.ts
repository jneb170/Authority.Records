// An agency's narrative templates, for the administrator who manages them (roadmap 2.4;
// Modules.Records.UI/Api/NarrativeTemplateApiEndpoints.cs): its own and its roles' to add, change and switch off or on, and the
// region's to hide (roadmap 3.11, D32). All need admin.picklists. The writer's own read (the templates offered for a report's offense codes) is api/narrativeTemplates.ts.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import { narrativeTemplatesRoot } from '../../api/narrativeTemplates';
import type { components } from '../../api/schema.gen';

export type NarrativeTemplate = components['schemas']['NarrativeTemplateDto'];
export type TemplateRole = components['schemas']['NarrativeTemplateRoleDto'];
export type SaveNarrativeTemplateRequest = components['schemas']['SaveNarrativeTemplateRequest'];

/** Every template of the agency and of its roles, and those its region offers: `from` says whose each is. */
export const narrativeTemplatesQuery = queryOptions({
  queryKey: [...narrativeTemplatesRoot, 'admin'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/narrative-templates', { signal })),
});

/** The agency's active roles by key and name; reading what they grant would need admin.roles. */
export const templateRolesQuery = queryOptions({
  queryKey: [...narrativeTemplatesRoot, 'roles'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/narrative-templates/roles', { signal })),
});

export const createNarrativeTemplate = (body: SaveNarrativeTemplateRequest) =>
  unwrap(() => api.POST('/api/v1/narrative-templates', { body }));

export const updateNarrativeTemplate = (id: string, body: SaveNarrativeTemplateRequest) =>
  unwrap(() => api.PUT('/api/v1/narrative-templates/{id}', { params: { path: { id } }, body }));

export const setNarrativeTemplateActive = (id: string, isActive: boolean) =>
  unwrap(() => api.PUT('/api/v1/narrative-templates/{id}/active', { params: { path: { id } }, body: { isActive } }));

/** Hides a template from the agency's writers (the region's alone), or from one role's people; or shows it to them again. */
export const setNarrativeTemplateHidden = (id: string, hidden: boolean, role?: string) =>
  unwrap(() =>
    api.PUT('/api/v1/narrative-templates/{id}/hidden', {
      params: { path: { id } },
      body: role === undefined ? { hidden } : { hidden, role },
    }),
  );
