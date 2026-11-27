// The take-over route for a record, from its lock route (`releaseUrl`, which every area's lock routes already give):
// every lockable record in the API takes a lock over at POST /api/v1/{area}/{id}/lock/take-over with a reason
// (http-api-conventions, "Record locks over HTTP"). So a screen gets take-over without code of its own. A record
// type whose API has no take-over route gets none here, and LockBanner keeps linking to the classic page for it;
// an area may also pass its own `takeOver` in its lock routes.
import { api, unwrap } from '../api/client';

export type TakeOverRoute = (reason: string) => Promise<unknown>;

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
  const init = (reason: string) => ({ params: { path: { id } }, body: { reason } });
  // One typed call per route, so a route that leaves the OpenAPI snapshot breaks the type check here.
  switch (area) {
    case 'incidents':
      return (reason) => unwrap(() => api.POST('/api/v1/incidents/{id}/lock/take-over', init(reason)));
    case 'arrests':
      return (reason) => unwrap(() => api.POST('/api/v1/arrests/{id}/lock/take-over', init(reason)));
    case 'names':
      return (reason) => unwrap(() => api.POST('/api/v1/names/{id}/lock/take-over', init(reason)));
    case 'locations':
      return (reason) => unwrap(() => api.POST('/api/v1/locations/{id}/lock/take-over', init(reason)));
    case 'citations':
      return (reason) => unwrap(() => api.POST('/api/v1/citations/{id}/lock/take-over', init(reason)));
    case 'narratives':
      return (reason) => unwrap(() => api.POST('/api/v1/narratives/{id}/lock/take-over', init(reason)));
    case 'protection-orders':
      return (reason) => unwrap(() => api.POST('/api/v1/protection-orders/{id}/lock/take-over', init(reason)));
    default:
      return undefined;
  }
}
