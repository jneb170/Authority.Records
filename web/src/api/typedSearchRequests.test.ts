// What the name and location searches send: typed text in a POST body, never in a URL (#342). The arrest searches
// have their own (features/arrests/api.test.ts).
import { QueryClient } from '@tanstack/react-query';
import { vi } from 'vitest';
import { locationListQuery } from '../features/locations/api';
import { nameListQuery } from '../features/names/api';
import { locationSearchQuery } from './lookups';

const sent: { method: string; url: string; body: unknown }[] = [];

beforeEach(() => {
  sent.length = 0;
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
      const url = new URL(request.url, 'http://localhost');
      const json = (body: unknown) =>
        new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
      if (url.pathname === '/api/v1/auth/antiforgery')
        return json({ headerName: 'RequestVerificationToken', requestToken: 't' });
      const text = await request.text();
      sent.push({ method: request.method, url: url.pathname + url.search, body: text ? JSON.parse(text) : undefined });
      return json({ items: [], pageNumber: 1, pageSize: 50, totalCount: 0 });
    }),
  );
});
afterEach(() => vi.unstubAllGlobals());

it('sends the name list’s typed filters in a POST body, not in the URL', async () => {
  await new QueryClient().fetchQuery(
    nameListQuery(
      { q: 'Carter', type: 'Person', heightMin: 60, sort: 'num', desc: true, page: 1, size: 50 },
      '1990-01-01',
      '1990-12-31',
    ),
  );
  expect(sent).toEqual([
    {
      method: 'POST',
      url: '/api/v1/names/search',
      body: expect.objectContaining({
        nameContains: 'Carter',
        nameType: 'Person',
        dateOfBirthFrom: '1990-01-01',
        dateOfBirthTo: '1990-12-31',
        heightInchesMin: 60,
      }),
    },
  ]);
});

it('sends the location list’s typed filters in a POST body, not in the URL', async () => {
  await new QueryClient().fetchQuery(
    locationListQuery({ q: '100 Main', city: 'Plano', zip: '75074', sort: 'num', desc: true, page: 1, size: 50 }),
  );
  expect(sent).toEqual([
    {
      method: 'POST',
      url: '/api/v1/locations/search',
      body: expect.objectContaining({ addressContains: '100 Main', city: 'Plano', zip: '75074' }),
    },
  ]);
});

it('sends the location picker’s address in a POST body, not in the URL', async () => {
  await new QueryClient().fetchQuery(locationSearchQuery('100 Main', 10));
  expect(sent).toEqual([
    { method: 'POST', url: '/api/v1/locations/search', body: expect.objectContaining({ addressContains: '100 Main' }) },
  ]);
});

it('asks the picker’s index for a whole address as typed, then without its direction and street type', async () => {
  await new QueryClient().fetchQuery(locationSearchQuery('909 E 14th St'));
  expect(sent.map((s) => (s.body as { addressContains: string }).addressContains)).toEqual([
    '909 E 14th St',
    '909 14th',
    '909 E 14th',
  ]);
  expect(sent.every((s) => s.method === 'POST' && s.url === '/api/v1/locations/search')).toBe(true);
});

it('keeps the picker’s answer to the typed text when a narrower search fails', async () => {
  const stub = vi.mocked(fetch);
  const original = stub.getMockImplementation();
  let n = 0;
  stub.mockImplementation(async (input, init) => {
    const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'), init);
    if (request.url.endsWith('/locations/search') && ++n === 2) return new Response('{}', { status: 500 });
    return (original as (a: RequestInfo | URL, b?: RequestInit) => Promise<Response>)(input, init);
  });
  const answer = await new QueryClient().fetchQuery(locationSearchQuery('909 E 14th St'));
  expect(answer.items).toEqual([]);
  expect(n).toBe(3);
});
