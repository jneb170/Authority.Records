// The prints and exports this feature sends: each one is a POST whose filters travel in the body, never in the URL
// (#342), and asks for the file as a blob.
import { vi } from 'vitest';
import { exportLocationList } from './api';

const sent: { method: string; url: string; body: unknown }[] = [];

beforeEach(() => {
  sent.length = 0;
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
      const url = new URL(request.url, 'http://localhost');
      if (url.pathname === '/api/v1/auth/antiforgery')
        return new Response(JSON.stringify({ headerName: 'RequestVerificationToken', requestToken: 't' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        });
      const text = await request.text();
      sent.push({ method: request.method, url: url.pathname + url.search, body: text ? JSON.parse(text) : undefined });
      return new Response('x', { status: 200, headers: { 'Content-Type': 'text/csv' } });
    }),
  );
});
afterEach(() => vi.unstubAllGlobals());

it('exports the location list with its filters in the body', async () => {
  await exportLocationList({
    q: 'Main',
    city: 'Austin',
    state: 'TX',
    sort: 'address',
    desc: false,
    page: 1,
    size: 50,
  })();
  expect(sent).toEqual([
    {
      method: 'POST',
      url: '/api/v1/locations/export',
      body: { addressContains: 'Main', city: 'Austin', stateId: 'TX', sort: 'address', descending: false },
    },
  ]);
});
