// An agency's narrative templates, for the administrator who manages them (roadmap 2.4;
// Modules.Records.UI/Api/NarrativeTemplateApiEndpoints.cs): list, add, change, switch off or on. All need
// admin.picklists. The writer's own read (the templates offered for a report's offense codes) is api/narrativeTemplates.ts.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type NarrativeTemplate = components['schemas']['NarrativeTemplateDto'];
export type SaveNarrativeTemplateRequest = components['schemas']['SaveNarrativeTemplateRequest'];

export const narrativeTemplateKeys = {
  /** Everything about templates: the administrator's list and the writer's offered ones. */
  root: ['narrative-templates'] as const,
  all: ['narrative-templates', 'admin'] as const,
};

/**
 * The agency's own templates. The answer holds its roles' and the region's too (roadmap 3.11, D32), which this screen
 * leaves out until it can say whose each is and hide the region's (PR 13b).
 */
export const narrativeTemplatesQuery = queryOptions({
  queryKey: narrativeTemplateKeys.all,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/narrative-templates', { signal })),
  select: (all) => all.filter((t) => t.from === 'Agency'),
});

export const createNarrativeTemplate = (body: SaveNarrativeTemplateRequest) =>
  unwrap(() => api.POST('/api/v1/narrative-templates', { body }));

export const updateNarrativeTemplate = (id: string, body: SaveNarrativeTemplateRequest) =>
  unwrap(() => api.PUT('/api/v1/narrative-templates/{id}', { params: { path: { id } }, body }));

export const setNarrativeTemplateActive = (id: string, isActive: boolean) =>
  unwrap(() => api.PUT('/api/v1/narrative-templates/{id}/active', { params: { path: { id } }, body: { isActive } }));
