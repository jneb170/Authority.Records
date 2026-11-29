// Narratives over /api/v1/narratives/{id}, whatever record they belong to: edit, delete and the narrative's own lock.
// Listing and adding go through the owner's routes (/incidents/{id}/narratives, /arrests/{id}/narratives), which the
// owner passes to the shared section (components/NarrativesSection.tsx, NarrativeOwner).
import type { components } from './schema.gen';
import { api, unwrap } from './client';

export type Narrative = components['schemas']['NarrativeDto'];
export type UpdateNarrativeRequest = components['schemas']['UpdateNarrativeRequest'];

/**
 * One narrative, read now (GET /narratives/{id}): what an editor starts from once it holds the narrative's lock, and
 * reads again after a save refused as stale. An editor takes its base version from here, never from the owner's list,
 * which may have been read before someone saved. This read is a copy too (the narrative's read model): while that copy
 * has not caught up with the narrative's last save its version matches nothing, and a save made with it is refused,
 * which the editor answers by reading again (NarrativesSection, `showRefusedAsStale`).
 */
export const readNarrative = (id: string, signal?: AbortSignal) =>
  unwrap(() => api.GET('/api/v1/narratives/{id}', { params: { path: { id } }, signal }));

/** Saves a narrative's title and text; requires the narrative's own lock. */
export const saveNarrative = (id: string, body: UpdateNarrativeRequest) =>
  unwrap(() => api.PUT('/api/v1/narratives/{id}', { params: { path: { id } }, body }));

export const deleteNarrative = (id: string) =>
  unwrap(() => api.DELETE('/api/v1/narratives/{id}', { params: { path: { id } } }));

export const narrativeLockRoutes = (id: string) => ({
  acquire: () => unwrap(() => api.POST('/api/v1/narratives/{id}/lock', { params: { path: { id } } })),
  renew: () => unwrap(() => api.POST('/api/v1/narratives/{id}/lock/renew', { params: { path: { id } } })),
  release: () => unwrap(() => api.DELETE('/api/v1/narratives/{id}/lock', { params: { path: { id } } })),
  releaseUrl: `/api/v1/narratives/${encodeURIComponent(id)}/lock`,
});
