/// <reference types="google.maps" />
// Loads Google's Maps JavaScript API once per page, only when a screen opens a map, with the jurisdiction's browser
// key from GET /api/v1/locations/map-settings. The CSP already allows Google's hosts (SecurityHeadersMiddleware.cs).
// No inline script: the script element is created here and Google calls back a named function on window.

let loading: Promise<typeof google.maps> | undefined;
let loadedKey: string | undefined;
// Google calls window.gm_authFailure once per page when it refuses the key, whether or not a map is open then, so
// the refusal is kept for the page: a map opened later shows it too, rather than drawing against a refused key.
let refused = false;
const refusalListeners = new Set<() => void>();

const callbackName = '__authorityRecordsMapsReady';

/**
 * Raised when the page already holds Google's script for another key (another user signed in in this tab, or the
 * jurisdiction's key was changed since the page loaded).
 */
export class MapsKeyChangedError extends Error {}

export function loadGoogleMaps(apiKey: string): Promise<typeof google.maps> {
  // Google's script cannot be unloaded, so a second key in one page (a user of another jurisdiction signed in
  // after a sign-out without a reload) is refused rather than served with the first jurisdiction's key.
  if (loading && loadedKey !== apiKey)
    return Promise.reject(new MapsKeyChangedError('Reload the page to load the map.'));
  if (loading) return loading;
  loadedKey = apiKey;
  loading = new Promise((resolve, reject) => {
    const w = window as unknown as Record<string, unknown>;
    w[callbackName] = () => resolve(google.maps);
    w.gm_authFailure = () => {
      refused = true;
      for (const listener of refusalListeners) listener();
    };
    const script = document.createElement('script');
    const params = new URLSearchParams({
      key: apiKey,
      v: 'weekly',
      libraries: 'geocoding',
      loading: 'async',
      callback: callbackName,
    });
    script.src = `https://maps.googleapis.com/maps/api/js?${params.toString()}`;
    script.async = true;
    script.onerror = () => {
      // Let a later opening try again with a fresh script element.
      loading = undefined;
      loadedKey = undefined;
      script.remove();
      reject(new Error('The map could not be loaded.'));
    };
    document.head.appendChild(script);
  });
  return loading;
}

/**
 * Google calls window.gm_authFailure when the key is refused (wrong, restricted to other sites, billing off) after the
 * script loaded. The callback runs at once when the key was already refused in this page, else when Google refuses
 * it. Returns a function that stops listening.
 */
export function onMapsAuthFailure(callback: () => void): () => void {
  if (refused) callback();
  refusalListeners.add(callback);
  return () => {
    refusalListeners.delete(callback);
  };
}
