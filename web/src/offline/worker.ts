// The app's service worker (roadmap 3.10, Documents/specs/3.10-offline-mode.md, D1, D2, D32): it keeps the files of the build it
// belongs to, so that /app/ opens with no connection, and does nothing else. What it does with a request is in workerRules.ts.
//
// Built by itself, into one classic script (vite.config.ts), and served as /app/sw.js only while the host switch is on
// (Modules.Records.UI/Endpoints/ServiceWorkerEndpoints.cs). With the switch off that address is a worker that removes itself. A
// page registers it only when somebody asked for that: today only the trial page (trial/device.ts).
import {
  answerIndex,
  cacheName,
  dropOlderStores,
  handlingOf,
  indexPath,
  keepFilesRequest,
  pageSourceQuestion,
  type PageSource,
  type WorkerBuild,
} from './workerRules';

declare const self: ServiceWorkerGlobalScope;
/** Written in by the build (vite.config.ts, `offlineWorker`). */
declare const __WORKER_BUILD__: WorkerBuild;

const build = __WORKER_BUILD__;
const files: ReadonlySet<string> = new Set(build.files);
const store = cacheName(build);

/** The device's copy of one of this build's files. The host's `Vary` is about compression, which the browser has undone. */
const kept = (path: string) =>
  // Storage that can't be read is no copy: the server is asked then, as if the file were not here.
  caches.match(path, { cacheName: store, ignoreVary: true }).catch(() => undefined);

/** Puts this build's files on the device, all of them or none. A redirect to another page is no file, and counts as a failure. */
async function keepFiles() {
  const cache = await caches.open(store);
  await cache.addAll([indexPath, ...build.files].map((path) => new Request(path, { redirect: 'error' })));
}

// If one file can't be fetched, this worker is not installed and the one before it stays.
self.addEventListener('install', (event) => {
  event.waitUntil(keepFiles());
});

// It takes over when no page of the build before it is open any more (no `skipWaiting`): never under an open form, and never
// taking away the files a page still open may ask for. The first one takes the pages already open, so the page that set it up
// is kept from then on.
self.addEventListener('activate', (event) => {
  event.waitUntil(
    (async () => {
      const { registration } = self;
      await dropOlderStores(caches, store, () => Boolean(registration.installing ?? registration.waiting));
      // The browser then sends the request for the app's page itself, as it would with no worker. One passed on by the worker
      // arrives without `Sec-Fetch-User`, by which the server knows that a person opened a page (SessionStateMiddleware), and
      // the idle lock would come earlier.
      await self.registration.navigationPreload?.enable();
      await self.clients.claim();
    })(),
  );
});

// How each open page came, by its client id. Gone when the browser stops the worker, and then a page is told nothing.
const sources = new Map<string, PageSource>();

self.addEventListener('fetch', (event) => {
  const { request } = event;
  switch (handlingOf(request, self.location.origin, files)) {
    case 'index':
      event.respondWith(
        (async () => {
          const { response, source } = await answerIndex(
            async () => ((await event.preloadResponse) as Response | undefined) ?? fetch(request),
            () => kept(indexPath),
          );
          if (event.resultingClientId) sources.set(event.resultingClientId, source);
          return response;
        })(),
      );
      break;
    case 'file':
      event.respondWith((async () => (await kept(new URL(request.url).pathname)) ?? fetch(request))());
      break;
    case 'leave':
      break;
  }
});

self.addEventListener('message', (event) => {
  const port = event.ports[0];
  if (event.data === pageSourceQuestion) {
    const page = event.source as Client | null;
    port?.postMessage((page && sources.get(page.id)) ?? null);
  } else if (event.data === keepFilesRequest) {
    // A worker is installed once, and its files can go without it: a page took both off the device, and while another page of the
    // app was open the browser gave the same worker back at the next `register`. One file tells of all of them.
    event.waitUntil(
      (async () => {
        if (!(await kept(indexPath))) await keepFiles();
      })().then(
        () => port?.postMessage(true),
        () => port?.postMessage(false),
      ),
    );
  }
});
