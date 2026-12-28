// What /app/sw.js is while offline mode's trial is switched off (ServiceWorkerEndpoints.cs; roadmap 3.10, D4): a service worker that
// takes itself off the device with the app files a working one kept there (web/src/offline/workerRules.ts, `cachePrefix`). It answers
// no request, so every page comes from the server from the moment it takes over. It never touches what a page itself stored.
//
// A browser asks for this file when a page of the app opens and once a day, and only a browser that has a worker asks at all.
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', (event) => {
  event.waitUntil(
    (async () => {
      const kept = (await caches.keys()).filter((name) => name.startsWith('ar-app-'));
      await Promise.all(kept.map((name) => caches.delete(name)));
      await self.registration.unregister();
    })(),
  );
});
