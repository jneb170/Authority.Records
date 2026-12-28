// Where to go after signing in. Only a path inside the app is accepted, so a crafted link can never send a signed-in
// user to another site or to a page outside the app (no open redirect).

export const appBase = '/app/';

/**
 * Where a signed-in user starts when no page was asked for (roadmap 3.11 PR 11): the route sends them on to their starting
 * screen (layout/startingScreen.ts). The server sends its own sign-ins here too (`WebAppEndpoints.StartPath`). Home stays at
 * `appBase`, so the menu's Home is always the home page.
 */
export const startPath = '/app/start';

/** The path to return to, or the app's home when `value` is missing or not a path inside the app. */
export function safeReturnPath(value: string | null | undefined, origin = window.location.origin): string {
  if (!value) return appBase;
  let url: URL;
  try {
    url = new URL(value, origin);
  } catch {
    return appBase;
  }
  if (url.origin !== origin) return appBase;
  let path: string;
  try {
    path = decodeURIComponent(url.pathname);
  } catch {
    return appBase;
  }
  if (!path.startsWith(appBase) || path.split('/').includes('..') || path.includes('\\')) return appBase;
  return url.pathname + url.search + url.hash;
}

/** The current location as a return path (inside the app). */
export function currentReturnPath(): string {
  return safeReturnPath(window.location.pathname + window.location.search + window.location.hash);
}

/** Where a sign-in goes: the page asked for, or the user's starting screen. The app's bare address asks for no page. */
export function signInTarget(returnTo: string | null | undefined): string {
  const path = safeReturnPath(returnTo);
  return path === appBase ? startPath : path;
}
