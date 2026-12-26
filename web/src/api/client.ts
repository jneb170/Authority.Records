// The one HTTP client for /api/v1, typed from the committed OpenAPI snapshot (web/openapi/v1.json → schema.gen.ts).
// Same origin, the Identity cookie (HttpOnly) does the authentication; this file adds the antiforgery header on
// unsafe methods, states on every request the agency the page loaded for (X-Active-Agency), and turns every error into
// an ApiProblem. Session-wide reactions (expired session, second factor
// required) are in auth/sessionEvents.ts; lock refusals go to locks/lockEvents.ts, for the lock a screen edits under.
import createClient, { type Middleware } from 'openapi-fetch';
import type { paths } from './schema.gen';
import { ApiProblem, ProblemCodes, readProblem } from './problems';
import { reauthentication } from '../auth/reauthentication';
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
  /** The request's address, where `response.url` has none (a response built from an XMLHttpRequest). */
  url?: string;
}

/**
 * Sends a request and returns its data, or throws an ApiProblem. `send` must be repeatable; it is sent again after a refusal
 * that did nothing on the server and that this client can put right:
 *  - `antiforgery`: once, with a fresh token, but only if the signed-in user is still the same one (another tab may have
 *    signed in as someone else; the action is never replayed as a different user);
 *  - `reauthentication-required`: each time the person has confirmed their password (roadmap 1.5 PR 7b). The password goes to
 *    its own request, never with this one, and that request is refused for a different user, so this one is never sent as one.
 */
export async function unwrap<T>(send: () => Promise<Result<T>>): Promise<T> {
  let hadFreshToken = false;
  for (;;) {
    const result = await send();
    if (result.response.ok) return result.data as T;

    const problem = await problemOf(result);
    if (problem.code === ProblemCodes.antiforgery && !hadFreshToken) {
      hadFreshToken = true;
      forgetAntiforgeryToken();
      if (await sessionEvents.sameUserStillSignedIn()) continue;
    }
    if (problem.code === ProblemCodes.reauthenticationRequired) {
      const answer = await reauthentication.ask();
      if (answer === 'confirmed') continue;
      if (answer === 'cancelled') throw notConfirmed();
    }
    const url = result.url ?? result.response.url;
    sessionEvents.reportProblem(problem, url);
    lockEvents.reportProblem(problem, url);
    throw problem;
  }
}

/** What a screen shows when the person closed the question: that the change they asked for was not made. */
const notConfirmed = () =>
  new ApiProblem(401, {
    status: 401,
    code: ProblemCodes.reauthenticationCancelled,
    title: 'Nothing was changed',
    detail: 'This change needs your password, and you closed the question without giving it.',
  });

async function problemOf<T>(result: Result<T>): Promise<ApiProblem> {
  // openapi-fetch has already read the body into `error` (parsed JSON when it was JSON).
  if (result.error && typeof result.error === 'object') {
    return new ApiProblem(result.response.status, { status: result.response.status, ...(result.error as object) });
  }
  return readProblem(result.response.clone()).catch(
    () => new ApiProblem(result.response.status, { status: result.response.status }),
  );
}

/** How much of a request body has been sent: `total` is 0 until the browser knows it. */
export type UploadProgress = (sent: number, total: number) => void;

/**
 * Sends a multipart form with POST and reports how much of it has gone (fetch reports no upload progress, so this is the
 * one request made with XMLHttpRequest: an attachment's upload, roadmap 1.8 PR 6). Everything else is as `api` and
 * `unwrap` do it: the page's agency stated, a write about a record edited under its lock confirmed first, the antiforgery
 * header, one replay after an `antiforgery` refusal while the same user is signed in, and a refusal reported to the
 * session and the locks before it is thrown as an ApiProblem. `signal` aborts it (an `AbortError`, as fetch); a network
 * failure is a `TypeError`, as fetch's.
 */
export async function postFormWithProgress<T>(
  path: string,
  form: FormData,
  { onProgress, signal }: { onProgress?: UploadProgress; signal?: AbortSignal } = {},
): Promise<T> {
  const url = new URL(path, window.location.origin).toString();
  return unwrap<T>(async () => {
    await lockEvents.confirmBeforeWrite(url);
    const { header, token } = await antiforgeryToken();
    const headers = { ...activeAgencyHeaders(), [header]: token, Accept: 'application/json' };
    const response = await sendWithXhr(url, form, headers, onProgress, signal);
    if (!response.ok) return { response, url };
    const text = await response.text();
    return { data: (text ? JSON.parse(text) : undefined) as T, response, url };
  });
}

function sendWithXhr(
  url: string,
  body: FormData,
  headers: Record<string, string>,
  onProgress: UploadProgress | undefined,
  signal: AbortSignal | undefined,
): Promise<Response> {
  return new Promise((resolve, reject) => {
    if (signal?.aborted) {
      reject(new DOMException('The upload was cancelled.', 'AbortError'));
      return;
    }
    const xhr = new XMLHttpRequest();
    xhr.open('POST', url);
    xhr.withCredentials = true;
    for (const [name, value] of Object.entries(headers)) xhr.setRequestHeader(name, value);
    const abort = () => xhr.abort();
    signal?.addEventListener('abort', abort, { once: true });
    const done = () => signal?.removeEventListener('abort', abort);
    if (onProgress) xhr.upload.addEventListener('progress', (e) => onProgress(e.loaded, e.lengthComputable ? e.total : 0));
    xhr.addEventListener('load', () => {
      done();
      const type = xhr.getResponseHeader('Content-Type');
      // A status with no body (204) takes no body in a Response.
      const noBody = xhr.status === 204 || xhr.status === 205 || xhr.status === 304;
      resolve(
        new Response(noBody ? null : xhr.responseText, {
          status: xhr.status,
          headers: type ? { 'Content-Type': type } : {},
        }),
      );
    });
    xhr.addEventListener('error', () => {
      done();
      reject(new TypeError('The upload could not reach the server.'));
    });
    xhr.addEventListener('abort', () => {
      done();
      reject(new DOMException('The upload was cancelled.', 'AbortError'));
    });
    xhr.send(body);
  });
}
