import { QueryClient } from '@tanstack/react-query';
import { vi } from 'vitest';
import { chargesInEffectQuery } from './lookups';

afterEach(() => vi.unstubAllGlobals());

it('asks GET /charges/in-effect with the date and each id once, as repeated parameters the route binds', async () => {
  const seen: string[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (request: Request) => {
      seen.push(new URL(request.url).pathname + new URL(request.url).search);
      return new Response('[]', { status: 200, headers: { 'Content-Type': 'application/json' } });
    }),
  );
  await new QueryClient().fetchQuery(chargesInEffectQuery('2024-03-01', ['b', 'a', 'b']));
  expect(seen).toEqual(['/api/v1/charges/in-effect?on=2024-03-01&ids=a&ids=b']);
});
