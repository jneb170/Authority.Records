// Creating a name and the search before create (/api/v1/names, /api/v1/names/matches), for every screen that enters
// a person or business: the Names screens and the "New name" dialogs of other record types. The rest of the names
// API is the Names area's (web/src/features/names/api.ts).
import { api, unwrap } from './client';
import type { components } from './schema.gen';

export type CreateNameRequest = components['schemas']['CreateNameRequest'];
export type CreateNameResponse = components['schemas']['CreateNameResponse'];
export type FindNameMatchesRequest = components['schemas']['FindNameMatchesRequest'];

/** Creates a name: 201 with the new record, or 200 when the agency's automatic linking used an existing one. */
export const createName = (body: CreateNameRequest) => unwrap(() => api.POST('/api/v1/names', { body }));

/**
 * Search before create. A POST, so an SSN or licence number never travels in a URL; and not a query, so nothing of
 * it becomes a query-cache key or stays in the cache.
 */
export const findMatches = (body: FindNameMatchesRequest, signal: AbortSignal) =>
  unwrap(() => api.POST('/api/v1/names/matches', { body, signal }));
