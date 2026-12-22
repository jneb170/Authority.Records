// The take-over route for a record, from its lock route (`releaseUrl`, which every area's lock routes already give):
// every lockable record in the API takes a lock over at POST /api/v1/{area}/{id}/lock/take-over with a reason and the
// holder the user confirmed taking it from
// (http-api-conventions, "Record locks over HTTP"). So a screen gets take-over without code of its own. A record
// type whose API has no take-over route gets none here, and LockBanner keeps linking to the classic page for it;
// an area may also pass its own `takeOver` in its lock routes.
import { api, unwrap } from '../api/client';

/**
 * Takes the lock over with the user's reason. `expectedHolderUserId` is the holder the user confirmed taking it from:
 * the API refuses the take-over when someone else holds the lock by then (TakeOverRequest.ExpectedHolderUserId).
 */
export type TakeOverRoute = (reason: string, expectedHolderUserId?: string) => Promise<unknown>;

/** The record path (`/api/v1/incidents/{id}`) of a lock route (`/api/v1/incidents/{id}/lock`), if it is one. */
export function recordPathOf(releaseUrl: string): string | undefined {
  const match = /^(\/api\/v1\/[a-z-]+\/[^/]+)\/lock$/.exec(releaseUrl);
  return match?.[1];
}

/** The take-over request for the record whose lock route is `releaseUrl`, or undefined when the API has none. */
export function takeOverRouteFor(releaseUrl: string): TakeOverRoute | undefined {
  const match = /^\/api\/v1\/([a-z-]+)\/([^/]+)\/lock$/.exec(releaseUrl);
  if (!match) return undefined;
  const [, area = '', encodedId = ''] = match;
  let id: string;
  try {
    id = decodeURIComponent(encodedId);
  } catch {
    return undefined;
  }
  const init = (reason: string, expectedHolderUserId?: string) => ({
    params: { path: { id } },
    body: { reason, expectedHolderUserId },
  });
  // One typed call per route, so a route that leaves the OpenAPI snapshot breaks the type check here.
  switch (area) {
    case 'incidents':
      return (reason, holder) => unwrap(() => api.POST('/api/v1/incidents/{id}/lock/take-over', init(reason, holder)));
    case 'arrests':
      return (reason, holder) => unwrap(() => api.POST('/api/v1/arrests/{id}/lock/take-over', init(reason, holder)));
    case 'names':
      return (reason, holder) => unwrap(() => api.POST('/api/v1/names/{id}/lock/take-over', init(reason, holder)));
    case 'locations':
      return (reason, holder) => unwrap(() => api.POST('/api/v1/locations/{id}/lock/take-over', init(reason, holder)));
    case 'citations':
      return (reason, holder) => unwrap(() => api.POST('/api/v1/citations/{id}/lock/take-over', init(reason, holder)));
    case 'narratives':
      return (reason, holder) => unwrap(() => api.POST('/api/v1/narratives/{id}/lock/take-over', init(reason, holder)));
    case 'property':
      return (reason, holder) => unwrap(() => api.POST('/api/v1/property/{id}/lock/take-over', init(reason, holder)));
    case 'vehicles':
      return (reason, holder) => unwrap(() => api.POST('/api/v1/vehicles/{id}/lock/take-over', init(reason, holder)));
    case 'protection-orders':
      return (reason, holder) =>
        unwrap(() => api.POST('/api/v1/protection-orders/{id}/lock/take-over', init(reason, holder)));
    case 'warrants':
      return (reason, holder) => unwrap(() => api.POST('/api/v1/warrants/{id}/lock/take-over', init(reason, holder)));
    case 'field-contacts':
      return (reason, holder) =>
        unwrap(() => api.POST('/api/v1/field-contacts/{id}/lock/take-over', init(reason, holder)));
    default:
      return undefined;
  }
}
