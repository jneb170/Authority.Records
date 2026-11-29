// What the arrest screens' searches send: typed text in a POST body, never in a URL (#342), and the incident search
// asking the server to leave out the incidents an arrest cannot be linked to.
import { QueryClient } from '@tanstack/react-query';
import { vi } from 'vitest';
import { arrestListQuery, incidentSearchQuery, nameSearchQuery } from './api';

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
      return json(url.pathname.startsWith('/api/v1/incidents') ? { page: { items: [] } } : { items: [] });
    }),
  );
});
afterEach(() => vi.unstubAllGlobals());

it('sends the suspect name of the arrest list in a POST body, not in the URL', async () => {
  await new QueryClient().fetchQuery(
    arrestListQuery({ q: 'Reyes', status: 'Open', sort: 'num', desc: true, page: 2, size: 50 }),
  );
  expect(sent).toEqual([
    {
      method: 'POST',
      url: '/api/v1/arrests/search',
      body: expect.objectContaining({ suspectContains: 'Reyes', status: 'Open', page: 2, pageSize: 50 }),
    },
  ]);
});

it('sends the arrestee search in a POST body, people only', async () => {
  await new QueryClient().fetchQuery(nameSearchQuery('Doe'));
  expect(sent).toEqual([
    {
      method: 'POST',
      url: '/api/v1/names/search',
      body: expect.objectContaining({ nameContains: 'Doe', nameType: 'Person' }),
    },
  ]);
});

it('sends the incident search in a POST body and asks the server to leave out voided and archived incidents', async () => {
  await new QueryClient().fetchQuery(incidentSearchQuery('26-000'));
  expect(sent).toEqual([
    {
      method: 'POST',
      url: '/api/v1/incidents/search',
      body: expect.objectContaining({ q: '26-000', excludeVoidedAndArchived: true }),
    },
  ]);
});
