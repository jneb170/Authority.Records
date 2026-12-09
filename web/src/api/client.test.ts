import { api, forgetAntiforgeryToken, unwrap } from './client';
import { ApiProblem } from './problems';
import { sessionEvents } from '../auth/sessionEvents';

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });

describe('unwrap', () => {
  let me: string;
  let antiforgeryFailures: number;
  const sent: Request[] = [];

  beforeEach(() => {
    me = 'user-1';
    antiforgeryFailures = 1;
    sent.length = 0;
    forgetAntiforgeryToken();
    sessionEvents.setUser('user-1');
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
        const path = new URL(request.url, 'http://localhost').pathname;
        if (path === '/api/v1/auth/antiforgery')
          return json(200, { headerName: 'RequestVerificationToken', requestToken: `t-${sent.length}` });
        if (path === '/api/v1/auth/me') return json(200, { userId: me });
        sent.push(request);
        if (antiforgeryFailures-- > 0) return json(400, { code: 'antiforgery', status: 400 });
        return new Response(null, { status: 204 });
      }),
    );
  });
  afterEach(() => vi.unstubAllGlobals());

  it('sends the antiforgery token on unsafe methods and retries once after an antiforgery refusal for the same user', async () => {
    await unwrap(() => api.POST('/api/v1/incidents/{id}/lock', { params: { path: { id: 'a' } } }));
    expect(sent).toHaveLength(2);
    expect(sent[0]?.headers.get('RequestVerificationToken')).toBeTruthy();
  });

  it('sends a lock release with keepalive, so the next page load cannot cut it off, and nothing else', async () => {
    antiforgeryFailures = 0;
    await unwrap(() => api.DELETE('/api/v1/incidents/{id}/lock', { params: { path: { id: 'a' } } }));
    await unwrap(() => api.POST('/api/v1/incidents/{id}/lock', { params: { path: { id: 'a' } } }));
    await unwrap(() => api.DELETE('/api/v1/incidents/{id}', { params: { path: { id: 'a' } } }));
    expect(sent.map((r) => [r.method, new URL(r.url).pathname, r.keepalive])).toEqual([
      ['DELETE', '/api/v1/incidents/a/lock', true],
      ['POST', '/api/v1/incidents/a/lock', false],
      ['DELETE', '/api/v1/incidents/a', false],
    ]);
    // The release keeps its antiforgery token.
    expect(sent[0]?.headers.get('RequestVerificationToken')).toBeTruthy();
  });

  it('never replays the request when another user signed in meanwhile', async () => {
    me = 'user-2';
    const onSignedOut = vi.fn();
    sessionEvents.connect({ onSignedOut, onUserChanged: () => {}, onAgencyChanged: () => {} });
    await expect(
      unwrap(() => api.POST('/api/v1/incidents/{id}/lock', { params: { path: { id: 'a' } } })),
    ).rejects.toBeInstanceOf(ApiProblem);
    expect(sent).toHaveLength(1);
    expect(onSignedOut).toHaveBeenCalled();
  });
});

describe("the page's agency (classic B0, D12)", () => {
  const agencyA = '0b6f3a52-6a1d-4c35-9f3e-0a5b8c1d2e3f';
  const agencyB = '7c2e9d41-1f8a-4b6c-8d2e-5f4a3b2c1d0e';
  let answers: Response[];
  const sent: Request[] = [];

  beforeEach(() => {
    sent.length = 0;
    answers = [];
    forgetAntiforgeryToken();
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-1', agencyA);
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
        const path = new URL(request.url, 'http://localhost').pathname;
        if (path === '/api/v1/auth/antiforgery')
          return json(200, { headerName: 'RequestVerificationToken', requestToken: `t-${sent.length}` });
        // The same user is still signed in, but the session has meanwhile moved to agency B.
        if (path === '/api/v1/auth/me') return json(200, { userId: 'user-1', agencyId: agencyB });
        sent.push(request);
        return answers.shift() ?? new Response(null, { status: 204 });
      }),
    );
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    sessionEvents.setUser(undefined);
  });

  it('is stated on every request, safe or not, and on a lock release', async () => {
    await unwrap(() => api.GET('/api/v1/incidents/{id}', { params: { path: { id: 'a' } } }));
    await unwrap(() => api.POST('/api/v1/incidents/{id}/lock', { params: { path: { id: 'a' } } }));
    await unwrap(() => api.DELETE('/api/v1/incidents/{id}/lock', { params: { path: { id: 'a' } } }));
    expect(sent.map((r) => [r.method, r.headers.get('X-Active-Agency')])).toEqual([
      ['GET', agencyA],
      ['POST', agencyA],
      ['DELETE', agencyA],
    ]);
  });

  it('is not stated before /auth/me has answered, nor for a user in no agency', async () => {
    sessionEvents.setUser(undefined);
    await unwrap(() => api.GET('/api/v1/incidents/{id}', { params: { path: { id: 'a' } } }));
    sessionEvents.setUser('super-1', null);
    await unwrap(() => api.GET('/api/v1/incidents/{id}', { params: { path: { id: 'a' } } }));
    expect(sent.map((r) => r.headers.has('X-Active-Agency'))).toEqual([false, false]);
  });

  it('is kept by the replay after an antiforgery refusal, even when /auth/me now names another agency', async () => {
    answers = [json(400, { code: 'antiforgery', status: 400 })];
    await unwrap(() => api.POST('/api/v1/incidents/{id}/lock', { params: { path: { id: 'a' } } }));
    expect(sent).toHaveLength(2);
    // The replay states the agency the page loaded for, so the server refuses it rather than run it in B.
    expect(sent.map((r) => r.headers.get('X-Active-Agency'))).toEqual([agencyA, agencyA]);
  });

  it('never replays an agency-changed refusal, and restarts the page', async () => {
    const onAgencyChanged = vi.fn();
    const onSignedOut = vi.fn();
    sessionEvents.connect({ onSignedOut, onUserChanged: () => {}, onAgencyChanged });
    answers = [json(409, { code: 'agency-changed', status: 409 })];
    const problem = await unwrap(() =>
      api.POST('/api/v1/incidents/{id}/lock', { params: { path: { id: 'a' } } }),
    ).catch((error: unknown) => error);
    expect(problem).toBeInstanceOf(ApiProblem);
    expect((problem as ApiProblem).code).toBe('agency-changed');
    expect(sent).toHaveLength(1);
    expect(onAgencyChanged).toHaveBeenCalledTimes(1);
    expect(onSignedOut).not.toHaveBeenCalled();
  });
});

describe('lock refusals', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('are reported with the path they were refused on, and nothing else is', async () => {
    const { lockEvents } = await import('../locks/lockEvents');
    const heard: string[] = [];
    const stop = lockEvents.subscribe((path, problem) => heard.push(`${path} ${problem.code}`));
    // A browser's response carries the URL it answered; a constructed one does not.
    const at = (response: Response) =>
      Object.defineProperty(response, 'url', { value: 'http://localhost/api/v1/incidents/a' });
    const answers = [
      at(json(409, { code: 'record.lock.ownership', status: 409 })),
      at(json(422, { code: 'incident.closed', status: 422 })),
    ];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) =>
        new URL(input instanceof Request ? input.url : String(input), 'http://localhost').pathname ===
        '/api/v1/auth/antiforgery'
          ? json(200, { headerName: 'X', requestToken: 't' })
          : answers.shift(),
      ),
    );
    for (let i = 0; i < 2; i++)
      await expect(
        unwrap(() => api.PUT('/api/v1/incidents/{id}', { params: { path: { id: 'a' } }, body: {} as never })),
      ).rejects.toBeInstanceOf(ApiProblem);
    stop();
    expect(heard).toEqual(['/api/v1/incidents/a record.lock.ownership']);
  });
});

describe('writes under a record lock', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('are not sent when the lock they are made under is refused', async () => {
    const { lockEvents } = await import('../locks/lockEvents');
    const refusal = new ApiProblem(409, { code: 'record.lock.required' });
    const stop = lockEvents.holdWhileEditing('/api/v1/incidents/a', async () => refusal);
    const fetchStub = vi.fn(async () => json(200, { headerName: 'X', requestToken: 't' }));
    vi.stubGlobal('fetch', fetchStub);
    await expect(
      unwrap(() => api.PUT('/api/v1/incidents/{id}', { params: { path: { id: 'a' } }, body: {} as never })),
    ).rejects.toBe(refusal);
    stop();
    expect(fetchStub).not.toHaveBeenCalled();
  });
});
