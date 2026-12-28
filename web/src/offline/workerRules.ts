// What the app's service worker does with a request (worker.ts; roadmap 3.10, D1, D2 and D32), kept apart from the worker's events
// so that it is tested without one. The rules, in full:
//  - the build's own scripts, styles and fonts come from the device, where the worker put them when it was installed;
//  - the app's page (index.html, for every address of a screen) comes from the server, and from the device when the server gives no
//    answer within three seconds, can't be reached, or is behind a proxy that says it is down (502, 503, 504);
//  - the worker leaves every other request alone, and so the browser sends it as if there were no worker. Nothing under /api/ is
//    ever kept or answered here.
//
// Nothing in this file may name a type of the page or of the worker alone: both programs compile it.

/** The build this worker belongs to, written into it by vite.config.ts. */
export interface WorkerBuild {
  /** A fingerprint of the build's files: another build, another store on the device. */
  id: string;
  /** The paths of the files to keep, without index.html. */
  files: readonly string[];
}

/** The folder of the worker's own requests: the app, and nothing else of the site. */
export const appPath = '/app/';

/** The app's page, which the host serves at every address of a screen (WebAppEndpoints.cs). */
export const indexPath = '/app/index.html';

/** What the worker's stores are named by. The worker that removes itself deletes by it (Endpoints/removing-worker.js). */
export const cachePrefix = 'ar-app-';

export const cacheName = (build: WorkerBuild) => cachePrefix + build.id;

/**
 * Deletes the files of the builds before this one, as its worker takes over. Not while a newer build's worker is on its way
 * (`newerComes`): a name doesn't tell an older build from a newer one, and the newer one's store may be half filled. That worker
 * deletes them all when its turn comes. Asked after the names are read, so a store that is among them has its worker counted.
 */
export async function dropOlderStores(
  stores: Pick<CacheStorage, 'keys' | 'delete'>,
  own: string,
  newerComes: () => boolean,
): Promise<void> {
  const others = (await stores.keys()).filter((name) => name.startsWith(cachePrefix) && name !== own);
  if (!newerComes()) await Promise.all(others.map((name) => stores.delete(name)));
}

/** How long the server has to answer with the app's page before the device's copy is shown (D32). */
export const indexLimitMs = 3_000;

/** The answers of a proxy or a host that is down, which open the app from the device too (D32). */
const serverDown = new Set([502, 503, 504]);

/** `index`: the app's page. `file`: one of the build's files. `leave`: not the worker's business. */
export type Handling = 'index' | 'file' | 'leave';

export function handlingOf(
  request: { method: string; mode: string; url: string },
  origin: string,
  files: ReadonlySet<string>,
): Handling {
  if (request.method !== 'GET') return 'leave';
  const url = new URL(request.url);
  if (url.origin !== origin || !url.pathname.startsWith(appPath)) return 'leave';
  if (request.mode === 'navigate') {
    // As the host's fallback decides (`{**path:nonfile}`): an address whose last part has a dot is a file, never a screen.
    const isScreen = !url.pathname.slice(url.pathname.lastIndexOf('/')).includes('.');
    return isScreen || url.pathname === indexPath ? 'index' : 'leave';
  }
  return files.has(url.pathname) ? 'file' : 'leave';
}

/** Where the page now open came from, for a page that asks (the trial's results). */
export interface PageSource {
  from: 'server' | 'device';
  /** Why the device's copy was shown. */
  because?: 'no answer in time' | 'not reached' | 'server down';
}

/**
 * The app's page: the server's answer, whatever it is (a redirect to the unlock page included), or the device's copy where
 * the rules above say so and there is one.
 */
export async function answerIndex(
  ask: () => Promise<Response>,
  kept: () => Promise<Response | undefined>,
  limitMs = indexLimitMs,
): Promise<{ response: Response; source: PageSource }> {
  const asked = ask();
  let timer: ReturnType<typeof setTimeout> | undefined;
  const late = new Promise<'late'>((resolve) => {
    timer = setTimeout(() => resolve('late'), limitMs);
  });
  let because: PageSource['because'];
  try {
    const first = await Promise.race([asked, late]);
    if (first === 'late') because = 'no answer in time';
    else if (serverDown.has(first.status)) because = 'server down';
    else return { response: first, source: { from: 'server' } };
  } catch {
    because = 'not reached';
  } finally {
    clearTimeout(timer);
  }
  const copy = await kept();
  if (copy) {
    // Shown without the server's answer, which may still fail: nobody is waiting for it any more.
    asked.catch(() => undefined);
    return { response: copy, source: { from: 'device', because } };
  }
  return { response: await asked, source: { from: 'server' } };
}

/** The message a page sends to its worker to learn its `PageSource`; the answer comes on the port sent with it. */
export const pageSourceQuestion = 'ar:how-was-this-page-opened';

/** The message by which a page has its worker see to it that the build's files are on the device; the answer is whether they are. */
export const keepFilesRequest = 'ar:keep-the-files';
