import { forgetAntiforgeryToken } from '../api/client';
import { recordPathOf, takeOverRouteFor } from './takeOverRoutes';

describe('take-over routes', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('finds the record and its take-over route from the lock route', () => {
    expect(recordPathOf('/api/v1/incidents/a1/lock')).toBe('/api/v1/incidents/a1');
    expect(recordPathOf('/api/v1/incidents/a1')).toBeUndefined();
    for (const area of [
      'incidents',
      'arrests',
      'citations',
      'names',
      'locations',
      'narratives',
      'property',
      'vehicles',
      'protection-orders',
      'warrants',
    ])
      expect(takeOverRouteFor(`/api/v1/${area}/a1/lock`), area).toBeTypeOf('function');
    expect(takeOverRouteFor('/api/v1/cases/a1/lock')).toBeUndefined();
    expect(takeOverRouteFor('/somewhere/else')).toBeUndefined();
  });

  it('posts the reason to the record’s take-over route with the antiforgery token', async () => {
    forgetAntiforgeryToken();
    const sent: Request[] = [];
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
        if (new URL(request.url).pathname === '/api/v1/auth/antiforgery')
          return new Response(JSON.stringify({ headerName: 'X-CSRF', requestToken: 't' }), {
            headers: { 'Content-Type': 'application/json' },
          });
        sent.push(request);
        return new Response(null, { status: 204 });
      }),
    );
    await takeOverRouteFor(`/api/v1/names/${encodeURIComponent('a 1')}/lock`)?.('Records review');
    expect(sent).toHaveLength(1);
    expect(sent[0]?.method).toBe('POST');
    expect(new URL(sent[0]?.url ?? '').pathname).toBe('/api/v1/names/a%201/lock/take-over');
    expect(sent[0]?.headers.get('X-CSRF')).toBe('t');
    expect(await sent[0]?.json()).toEqual({ reason: 'Records review' });

    // With the holder the user confirmed, the API refuses the take-over if someone else holds the lock by then.
    await takeOverRouteFor('/api/v1/property/p1/lock')?.('Off shift', 'u2');
    expect(sent).toHaveLength(2);
    expect(new URL(sent[1]?.url ?? '').pathname).toBe('/api/v1/property/p1/lock/take-over');
    expect(await sent[1]?.json()).toEqual({ reason: 'Off shift', expectedHolderUserId: 'u2' });

    // Citations send the holder too (1.25 PR 11a: their take-over takes TakeOverRequest).
    await takeOverRouteFor('/api/v1/citations/c1/lock')?.('Off shift', 'u3');
    expect(sent).toHaveLength(3);
    expect(new URL(sent[2]?.url ?? '').pathname).toBe('/api/v1/citations/c1/lock/take-over');
    expect(await sent[2]?.json()).toEqual({ reason: 'Off shift', expectedHolderUserId: 'u3' });
  });
});
