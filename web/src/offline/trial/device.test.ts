// What the trial makes of the server's and the worker's answers (roadmap 3.10, PR 4). The browser's own worker and store are in
// e2e/offline-trial.spec.ts.
import { keepFilesRequest } from '../workerRules';
import { askServer, keepApp } from './device';

afterEach(() => vi.unstubAllGlobals());

describe('whether the trial is switched on', () => {
  const serverSays = (answer: () => Promise<Response>) => vi.stubGlobal('fetch', vi.fn(answer));

  it('is on where the server says so, with its build', async () => {
    serverSays(() => Promise.resolve(Response.json({ revision: 'abc1234' })));
    expect(await askServer()).toEqual({ state: 'on', revision: 'abc1234' });
  });

  it('is off only on the switch’s own 404', async () => {
    serverSays(() => Promise.resolve(new Response('', { status: 404 })));
    expect(await askServer()).toEqual({ state: 'off' });
  });

  it.each([429, 500, 502, 503, 504])('is not known on a %i', async (status) => {
    serverSays(() => Promise.resolve(new Response('', { status })));
    expect(await askServer()).toEqual({ state: 'unreachable' });
  });

  it('is not known with no connection, or where another network’s page answers', async () => {
    serverSays(() => Promise.reject(new TypeError('Failed to fetch')));
    expect(await askServer()).toEqual({ state: 'unreachable' });
    serverSays(() => Promise.resolve(new Response('<title>Welcome to our Wi-Fi</title>')));
    expect(await askServer()).toEqual({ state: 'unreachable' });
  });
});

describe('putting the app on the device', () => {
  /** A browser whose `register` gives a worker that is there already, and answers as told, or not at all. */
  function browserHasWorker(answer: boolean | undefined) {
    const postMessage = vi.fn((_question: string, [port]: MessagePort[]) => {
      if (answer !== undefined) port?.postMessage(answer);
    });
    const register = vi.fn(() => Promise.resolve({ active: { state: 'activated', postMessage } }));
    vi.stubGlobal('navigator', { serviceWorker: { register } });
    return { postMessage, register };
  }

  it('has a worker that was there already see to its files', async () => {
    const { postMessage, register } = browserHasWorker(true);
    await keepApp();
    expect(register).toHaveBeenCalledWith('/app/sw.js', { scope: '/app/', updateViaCache: 'none' });
    expect(postMessage).toHaveBeenCalledWith(keepFilesRequest, expect.anything());
  });

  it('fails where the worker can’t get the files, and where it says nothing (the switch was turned off meanwhile)', async () => {
    browserHasWorker(false);
    await expect(keepApp()).rejects.toThrow('could not keep the app’s files');
    browserHasWorker(undefined);
    await expect(keepApp(10)).rejects.toThrow('could not keep the app’s files');
  });
});
