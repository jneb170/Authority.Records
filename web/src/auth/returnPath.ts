// Where to go after signing in. Only a path inside the app is accepted, so a crafted link can never send a signed-in
// user to another site or to a page outside the app (no open redirect).

export const appBase = '/app/';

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
