// The one request sent with XMLHttpRequest (an attachment's upload, roadmap 1.8 PR 6): the same headers, replay and
// reporting as every other request through `unwrap`, with the progress fetch cannot give.
import { activeAgencyHeader, forgetAntiforgeryToken, postFormWithProgress } from './client';
import { ApiProblem } from './problems';
import { sessionEvents } from '../auth/sessionEvents';
import { lockEvents } from '../locks/lockEvents';

interface Sent {
  url: string;
  headers: Record<string, string>;
  body: FormData;
}

/** Answers in turn, each a status and a body; progress is reported in two steps before each answer. */
function fakeXhr(answers: { status: number; body?: unknown }[], sent: Sent[]) {
  return class FakeXhr {
    status = 0;
    responseText = '';
    upload = new EventTarget();
    private listeners = new EventTarget();
    private headers: Record<string, string> = {};
    private url = '';
    withCredentials = false;
    open(_method: string, url: string) {
      this.url = url;
    }
    setRequestHeader(name: string, value: string) {
      this.headers[name] = value;
    }
    getResponseHeader(name: string) {
      return name === 'Content-Type' ? 'application/json' : null;
    }
    addEventListener(type: string, listener: EventListener) {
      this.listeners.addEventListener(type, listener);
    }
    abort() {
      this.listeners.dispatchEvent(new Event('abort'));
    }
    send(body: FormData) {
      sent.push({ url: this.url, headers: this.headers, body });
      // No answer left: the upload hangs until it is aborted.
      const answer = answers.shift();
      if (!answer) return;
      queueMicrotask(() => {
        for (const loaded of [50, 100])
          this.upload.dispatchEvent(Object.assign(new Event('progress'), { loaded, total: 100, lengthComputable: true }));
        this.status = answer.status;
        this.responseText = answer.body === undefined ? '' : JSON.stringify(answer.body);
        this.listeners.dispatchEvent(new Event('load'));
      });
    }
  };
}

describe('postFormWithProgress', () => {
  const sent: Sent[] = [];
  const agency = '0b6f3a52-6a1d-4c35-9f3e-0a5b8c1d2e3f';
  beforeEach(() => {
    sent.length = 0;
    forgetAntiforgeryToken();
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-1', agency);
    let token = 0;
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const path = new URL(input instanceof Request ? input.url : String(input), 'http://localhost').pathname;
        if (path === '/api/v1/auth/antiforgery')
          return new Response(JSON.stringify({ headerName: 'RequestVerificationToken', requestToken: `t${++token}` }), {
            status: 200,
          });
        return new Response(JSON.stringify({ userId: 'user-1' }), { status: 200 });
      }),
    );
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    sessionEvents.setUser(undefined);
  });

  it("states the page's agency, sends the antiforgery token and reports the progress", async () => {
    vi.stubGlobal('XMLHttpRequest', fakeXhr([{ status: 201, body: { id: 'a1' } }], sent));
    const progress: number[] = [];
    const form = new FormData();
    form.append('title', 'Scene');
    const answer = await postFormWithProgress<{ id: string }>('/api/v1/incidents/i1/attachments', form, {
      onProgress: (s) => progress.push(s),
    });
    expect(answer).toEqual({ id: 'a1' });
    expect(progress).toEqual([50, 100]);
    expect(sent[0]?.url).toMatch(/\/api\/v1\/incidents\/i1\/attachments$/);
    expect(sent[0]?.headers[activeAgencyHeader]).toBe(agency);
    expect(sent[0]?.headers.RequestVerificationToken).toBe('t1');
  });

  it('sends it once more with a new token after an antiforgery refusal, and throws other refusals as problems', async () => {
    vi.stubGlobal(
      'XMLHttpRequest',
      fakeXhr(
        [
          { status: 400, body: { code: 'antiforgery', status: 400 } },
          { status: 413, body: { code: 'too-large', status: 413, errors: { Upload: ['Too big.'] } } },
        ],
        sent,
      ),
    );
    const refusal = await postFormWithProgress('/api/v1/incidents/i1/attachments', new FormData()).catch((e) => e);
    expect(sent.map((s) => s.headers.RequestVerificationToken)).toEqual(['t1', 't2']);
    expect(refusal).toBeInstanceOf(ApiProblem);
    expect((refusal as ApiProblem).code).toBe('too-large');
    expect((refusal as ApiProblem).problem.errors).toEqual({ Upload: ['Too big.'] });
  });

  it('reports a lock refusal to the record lock with the request address', async () => {
    vi.stubGlobal('XMLHttpRequest', fakeXhr([{ status: 409, body: { code: 'record.lock', status: 409 } }], sent));
    const heard: string[] = [];
    const stop = lockEvents.subscribe((path) => heard.push(path));
    await expect(postFormWithProgress('/api/v1/arrests/a1/attachments', new FormData())).rejects.toBeInstanceOf(
      ApiProblem,
    );
    stop();
    expect(heard).toEqual(['/api/v1/arrests/a1/attachments']);
  });

  it('stops an upload under way when aborted, and says so as fetch does', async () => {
    vi.stubGlobal('XMLHttpRequest', fakeXhr([], sent));
    const controller = new AbortController();
    const upload = postFormWithProgress('/api/v1/incidents/i1/attachments', new FormData(), { signal: controller.signal });
    await vi.waitFor(() => expect(sent).toHaveLength(1));
    controller.abort();
    await expect(upload).rejects.toMatchObject({ name: 'AbortError' });
  });

  it('stops when aborted, as fetch does', async () => {
    vi.stubGlobal('XMLHttpRequest', fakeXhr([{ status: 201, body: {} }], sent));
    const controller = new AbortController();
    controller.abort();
    await expect(
      postFormWithProgress('/api/v1/incidents/i1/attachments', new FormData(), { signal: controller.signal }),
    ).rejects.toMatchObject({ name: 'AbortError' });
    expect(sent).toHaveLength(0);
  });
});
