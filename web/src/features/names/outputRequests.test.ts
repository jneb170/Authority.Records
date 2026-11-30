// The prints and exports this feature sends: each one is a POST whose filters travel in the body, never in the URL
// (#342), and asks for the file as a blob.
import { vi } from 'vitest';
import { exportNameList } from './api';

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

it('exports the name list with the date-of-birth bounds the list sent, in the body', async () => {
  await exportNameList(
    { q: 'Doe', type: 'Person', sex: 's1', heightMin: 60, sort: 'lastname', desc: false, page: 1, size: 50 },
    '1990-01-01',
    '2000-01-01',
  )();
  expect(sent).toEqual([
    {
      method: 'POST',
      url: '/api/v1/names/export',
      body: {
        nameContains: 'Doe',
        nameType: 'Person',
        sexId: 's1',
        dateOfBirthFrom: '1990-01-01',
        dateOfBirthTo: '2000-01-01',
        heightInchesMin: 60,
        sort: 'lastname',
        descending: false,
      },
    },
  ]);
});
