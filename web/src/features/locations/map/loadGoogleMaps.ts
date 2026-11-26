/// <reference types="google.maps" />
// Loads Google's Maps JavaScript API once per page, only when a screen opens a map, with the jurisdiction's browser
// key from GET /api/v1/locations/map-settings. The CSP already allows Google's hosts (SecurityHeadersMiddleware.cs).
// No inline script: the script element is created here and Google calls back a named function on window.

let loading: Promise<typeof google.maps> | undefined;
let loadedKey: string | undefined;

const callbackName = '__authorityRecordsMapsReady';

export function loadGoogleMaps(apiKey: string): Promise<typeof google.maps> {
  // A key changed mid-session (an administrator edited it) needs a page load; the first key stays in use until then.
  if (loading && loadedKey === apiKey) return loading;
  if (loading) return loading;
  loadedKey = apiKey;
  loading = new Promise((resolve, reject) => {
    const w = window as unknown as Record<string, unknown>;
    w[callbackName] = () => resolve(google.maps);
    const script = document.createElement('script');
    const params = new URLSearchParams({
      key: apiKey,
      v: 'weekly',
      libraries: 'places,geocoding',
      loading: 'async',
      callback: callbackName,
    });
    script.src = `https://maps.googleapis.com/maps/api/js?${params.toString()}`;
    script.async = true;
    script.onerror = () => {
      loading = undefined;
      reject(new Error('The map could not be loaded.'));
    };
    document.head.appendChild(script);
  });
  return loading;
}
