// The signed-in person's own narrative templates, and which of the others they are given they took off their list (roadmap 3.11,
// D32; Modules.Records.UI/Api/NarrativeTemplateApiEndpoints.cs, /me/narrative-templates). For whoever writes records; no request
// names a user.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import { narrativeTemplatesRoot } from '../../api/narrativeTemplates';
import type { components } from '../../api/schema.gen';

export type MyNarrativeTemplates = components['schemas']['MyNarrativeTemplatesDto'];
export type MyNarrativeTemplate = components['schemas']['MyNarrativeTemplateDto'];
type SaveTemplateRequest = components['schemas']['SaveTemplateRequest'];

export const myNarrativeTemplatesQuery = queryOptions({
  queryKey: [...narrativeTemplatesRoot, 'mine'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/narrative-templates', { signal })),
});

export const createMyNarrativeTemplate = (body: SaveTemplateRequest) =>
  unwrap(() => api.POST('/api/v1/me/narrative-templates', { body }));

export const updateMyNarrativeTemplate = (id: string, body: SaveTemplateRequest) =>
  unwrap(() => api.PUT('/api/v1/me/narrative-templates/{id}', { params: { path: { id } }, body }));

export const deleteMyNarrativeTemplate = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/me/narrative-templates/{id}', { params: { path: { id } } }));

export const hideNarrativeTemplateFromMe = (id: string, hidden: boolean) =>
  unwrap(() => api.PUT('/api/v1/me/narrative-templates/{id}/hidden', { params: { path: { id } }, body: { hidden } }));
