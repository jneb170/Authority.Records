// The one HTTP client for /api/v1, typed from the committed OpenAPI snapshot (web/openapi/v1.json → schema.gen.ts).
// Same origin, the Identity cookie (HttpOnly) does the authentication; this file adds the antiforgery header on
// unsafe methods, states on every request the agency the page loaded for (X-Active-Agency), and turns every error into
// an ApiProblem. Session-wide reactions (expired session, second factor
// required) are in auth/sessionEvents.ts; lock refusals go to locks/lockEvents.ts, for the lock a screen edits under.
import createClient, { type Middleware } from 'openapi-fetch';
import type { paths } from './schema.gen';
import { ApiProblem, ProblemCodes, readProblem } from './problems';
import { sessionEvents } from '../auth/sessionEvents';
import { lockEvents } from '../locks/lockEvents';

const unsafeMethods = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

// The antiforgery request token, in memory only. Bound to the signed-in user, so it is dropped on every sign-in and
// sign-out (forgetAntiforgeryToken) and fetched again on the next unsafe request.
let antiforgery: { header: string; token: string } | undefined;
let pending: Promise<{ header: string; token: string }> | undefined;

/** The token if one is held now, for a request that cannot wait (a lock release while the page unloads). */
export function cachedAntiforgeryToken(): { header: string; token: string } | undefined {
  return antiforgery;
}

export function forgetAntiforgeryToken() {
  antiforgery = undefined;
  pending = undefined;
}

export async function antiforgeryToken(): Promise<{ header: string; token: string }> {
  if (antiforgery) return antiforgery;
  pending ??= fetch('/api/v1/auth/antiforgery', { credentials: 'same-origin', headers: { Accept: 'application/json' } })
    .then(async (response) => {
      if (!response.ok) throw await readProblem(response);
      const body = (await response.json()) as { headerName: string; requestToken: string };
      antiforgery = { header: body.headerName, token: body.requestToken };
      return antiforgery;
    })
    .finally(() => {
      pending = undefined;
    });
  return pending;
}

/** The header the page's agency travels in (Modules.Records.UI/Api/ApiActiveAgencyFilter.cs). */
export const activeAgencyHeader = 'X-Active-Agency';

/**
 * The agency this page loaded for, stated on every request (classic B0, D12): an assertion the server checks against the
 * session, never a choice. A request sent after another tab moved the session elsewhere is refused (409
 * `agency-changed`) rather than run in an agency the screen does not show. Empty until /auth/me has answered, and for a
 * user in no agency. For the requests that bypass the client too (the lock release while the page unloads).
 */
export function activeAgencyHeaders(): Record<string, string> {
  const agencyId = sessionEvents.currentAgencyId;
  return agencyId ? { [activeAgencyHeader]: agencyId } : {};
}

/** True for a record's lock route (`/api/v1/{records}/{id}/lock`), not its renew or take-over sub-routes. */
const isLockRoute = (url: string) => new URL(url, window.location.origin).pathname.endsWith('/lock');

const middleware: Middleware = {
  async onRequest({ request }) {
    // Read when the request is built, so the replay after an `antiforgery` refusal still states the page's agency.
    for (const [name, value] of Object.entries(activeAgencyHeaders())) request.headers.set(name, value);
    if (unsafeMethods.has(request.method)) {
      // Not sent on a record lock that has been taken over (locks/lockEvents.ts): throws the lock's refusal instead.
      await lockEvents.confirmBeforeWrite(request.url);
      const { header, token } = await antiforgeryToken();
      request.headers.set(header, token);
      // A lock release (DELETE …/lock) outlives the page: the user often presses Release and moves on at once, and an
      // ordinary request is cut off by the next page load, leaving the record locked until the lock times out.
      if (request.method === 'DELETE' && isLockRoute(request.url)) return new Request(request, { keepalive: true });
    }
    return request;
  },
};

export const api = createClient<paths>({
  // Absolute, so the Request objects are valid wherever they are built (the browser resolves it to the same origin).
  baseUrl: window.location.origin,
  // Looked up on each call, not captured once, so a test (or a service worker shim) can replace fetch.
  fetch: (request: Request) => globalThis.fetch(request),
  credentials: 'same-origin',
  headers: { Accept: 'application/json' },
});
api.use(middleware);

interface Result<T> {
  data?: T;
  error?: unknown;
  response: Response;
}

/**
 * Sends a request and returns its data, or throws an ApiProblem. `send` must be repeatable: after an `antiforgery`
 * refusal it is sent once more with a fresh token, but only if the signed-in user is still the same one
 * (another tab may have signed in as someone else; the action is never replayed as a different user).
 */
export async function unwrap<T>(send: () => Promise<Result<T>>): Promise<T> {
  let result = await send();
  if (!result.response.ok) {
    let problem = await problemOf(result);
    if (problem.code === ProblemCodes.antiforgery) {
      forgetAntiforgeryToken();
      if (await sessionEvents.sameUserStillSignedIn()) {
        result = await send();
        if (result.response.ok) return result.data as T;
        problem = await problemOf(result);
      }
    }
    sessionEvents.reportProblem(problem, result.response.url);
    lockEvents.reportProblem(problem, result.response.url);
    throw problem;
  }
  return result.data as T;
}

async function problemOf<T>(result: Result<T>): Promise<ApiProblem> {
  // openapi-fetch has already read the body into `error` (parsed JSON when it was JSON).
  if (result.error && typeof result.error === 'object') {
    return new ApiProblem(result.response.status, { status: result.response.status, ...(result.error as object) });
  }
  return readProblem(result.response.clone()).catch(
    () => new ApiProblem(result.response.status, { status: result.response.status }),
  );
}
