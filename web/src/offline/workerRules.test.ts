// What the app's worker may answer, and when it shows the device's copy (roadmap 3.10, D1, D2, D32); and the worker that takes its place
// when the trial is switched off, which the host holds (Modules.Records.UI/Endpoints/removing-worker.js).
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { answerIndex, cacheName, dropOlderStores, handlingOf } from './workerRules';

const origin = 'https://records.example';
const files = new Set(['/app/assets/index-abc.js', '/app/assets/index-abc.css']);
const asked = (path: string, mode = 'cors', method = 'GET') =>
  handlingOf({ method, mode, url: new URL(path, origin).href }, origin, files);

describe('which requests are the worker’s', () => {
  it.each(['/app/', '/app/incidents', '/app/incidents/42?tab=people', '/app/index.html'])(
    'answers for the app’s page at %s',
    (path) => {
      expect(asked(path, 'navigate')).toBe('index');
    },
  );

  it('answers for the build’s own files', () => {
    expect(asked('/app/assets/index-abc.js')).toBe('file');
  });

  it.each([
    ['the API', '/api/v1/incidents', 'cors'],
    ['the API, opened as a page', '/api/v1/attachments/7/file', 'navigate'],
    ['the account pages', '/Account/Unlock', 'navigate'],
    ['a photo', '/mugshots/7', 'no-cors'],
    ['the site’s root', '/', 'navigate'],
    ['another build’s file', '/app/assets/index-old.js', 'cors'],
    ['the worker itself', '/app/sw.js', 'cors'],
    ['the trial’s switch', '/app/offline/trial.json', 'cors'],
    ['a file opened as a page', '/app/assets/features.png', 'navigate'],
    ['another site', 'https://elsewhere.example/app/', 'navigate'],
  ])('leaves %s to the browser', (_, path, mode) => {
    expect(asked(path, mode)).toBe('leave');
  });

  it('leaves everything but a GET to the browser', () => {
    expect(asked('/app/', 'navigate', 'POST')).toBe('leave');
    expect(asked('/app/assets/index-abc.js', 'cors', 'HEAD')).toBe('leave');
  });
});

describe('the app’s page', () => {
  const copy = new Response('the device’s copy');
  const kept = () => Promise.resolve<Response | undefined>(copy);
  const nothingKept = () => Promise.resolve(undefined);

  it('is the server’s where it answers', async () => {
    const fromServer = new Response('the server’s');
    const { response, source } = await answerIndex(() => Promise.resolve(fromServer), kept);
    expect(response).toBe(fromServer);
    expect(source).toEqual({ from: 'server' });
  });

  it.each([400, 403, 404, 500])('is the server’s where it answers with %i', async (status) => {
    const { source } = await answerIndex(() => Promise.resolve(new Response('no', { status })), kept);
    expect(source).toEqual({ from: 'server' });
  });

  it.each([502, 503, 504])('is the device’s where a proxy says %i', async (status) => {
    const { response, source } = await answerIndex(() => Promise.resolve(new Response('down', { status })), kept);
    expect(response).toBe(copy);
    expect(source).toEqual({ from: 'device', because: 'server down' });
  });

  it('is the device’s where the server can’t be reached', async () => {
    const { response, source } = await answerIndex(() => Promise.reject(new TypeError('Failed to fetch')), kept);
    expect(response).toBe(copy);
    expect(source).toEqual({ from: 'device', because: 'not reached' });
  });

  it('is the device’s where the server has not answered in time, and a late failure troubles nobody', async () => {
    let fail: (reason: Error) => void = () => {};
    const never = new Promise<Response>((_, reject) => (fail = reject));
    const { response, source } = await answerIndex(() => never, kept, 1);
    fail(new TypeError('Failed to fetch'));
    expect(response).toBe(copy);
    expect(source).toEqual({ from: 'device', because: 'no answer in time' });
  });

  it('is the proxy’s own answer where the device has no copy', async () => {
    const down = new Response('down', { status: 503 });
    const { response, source } = await answerIndex(() => Promise.resolve(down), nothingKept);
    expect(response).toBe(down);
    expect(source).toEqual({ from: 'server' });
  });

  it('waits for the server where the device has no copy', async () => {
    let answer: (response: Response) => void = () => {};
    const slow = new Promise<Response>((done) => (answer = done));
    const fromServer = new Response('the server’s, late');
    // It answers only once the time is up and the device was asked.
    const nothingKeptThen = () => {
      answer(fromServer);
      return nothingKept();
    };
    expect(await answerIndex(() => slow, nothingKeptThen, 1)).toEqual({
      response: fromServer,
      source: { from: 'server' },
    });
    await expect(answerIndex(() => Promise.reject(new TypeError('Failed to fetch')), nothingKept)).rejects.toThrow(
      'Failed to fetch',
    );
  });
});

describe('the files of the builds before', () => {
  const [older, own, newer] = ['a', 'b', 'c'].map((id) => cacheName({ id, files: [] })) as [string, string, string];
  const device = (...names: string[]) => {
    const stores = new Set(names);
    return {
      stores,
      keys: () => Promise.resolve([...stores]),
      delete: (name: string) => Promise.resolve(stores.delete(name)),
    };
  };

  it('go when a build takes over, and nothing else goes', async () => {
    const caches = device(older, own, 'somebody-else');
    await dropOlderStores(caches, own, () => false);
    expect([...caches.stores]).toEqual([own, 'somebody-else']);
  });

  it('stay while a newer build is on its way, whose files would go with them', async () => {
    const caches = device(older, own, newer);
    // Its worker shows up only as the names are read.
    let comes = false;
    const keys = () => {
      comes = true;
      return caches.keys();
    };
    await dropOlderStores({ ...caches, keys }, own, () => comes);
    expect([...caches.stores]).toEqual([older, own, newer]);
  });
});

describe('the worker that takes itself off (the switch is off)', () => {
  const script = readFileSync(
    resolve(import.meta.dirname, '../../../Modules.Records.UI/Endpoints/removing-worker.js'),
    'utf8',
  );

  it('removes the working worker’s stores and itself, and answers no request', async () => {
    const listeners = new Map<string, (event: { waitUntil: (work: Promise<unknown>) => void }) => void>();
    const stores = new Set([cacheName({ id: 'one', files: [] }), cacheName({ id: 'two', files: [] }), 'somebody-else']);
    const unregister = vi.fn(() => Promise.resolve(true));
    const skipWaiting = vi.fn();
    const self = {
      addEventListener: (name: string, listener: never) => listeners.set(name, listener),
      registration: { unregister },
      skipWaiting,
    };
    const caches = {
      keys: () => Promise.resolve([...stores]),
      delete: (name: string) => Promise.resolve(stores.delete(name)),
    };
    // The host serves this file as it stands, to a scope that has `self` and `caches`.
    new Function('self', 'caches', script)(self, caches);

    const work: Promise<unknown>[] = [];
    const event = { waitUntil: (promise: Promise<unknown>) => void work.push(promise) };
    listeners.get('install')?.(event);
    listeners.get('activate')?.(event);
    await Promise.all(work);

    expect([...listeners.keys()].sort()).toEqual(['activate', 'install']);
    expect(skipWaiting).toHaveBeenCalled();
    expect([...stores]).toEqual(['somebody-else']);
    expect(unregister).toHaveBeenCalled();
  });
});
