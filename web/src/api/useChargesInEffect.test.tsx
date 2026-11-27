// The shared in-effect hook (GET /charges/in-effect): the server's answer only, for the date on screen, asked once the
// date settles, in requests of at most 100 ids, and a flag when the check failed.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { renderHook } from '@testing-library/react';
import { vi } from 'vitest';

const server = vi.hoisted(() => ({
  notInEffectOn: '2026-11-21',
  fail: false,
  asked: [] as { on: string; ids: readonly string[] }[],
}));
vi.mock('./lookups', async (original) => ({
  ...(await original<typeof import('./lookups')>()),
  chargesInEffectQuery: (on: string, ids: readonly string[]) => ({
    queryKey: ['charges', 'in-effect', on, [...ids]],
    queryFn: () => {
      server.asked.push({ on, ids: [...ids] });
      if (server.fail) return Promise.reject(new Error('down'));
      return Promise.resolve(ids.map((chargeId) => ({ chargeId, inEffect: on !== server.notInEffectOn })));
    },
  }),
}));

const { useChargesInEffect } = await import('./useChargesInEffect');

beforeEach(() => {
  server.notInEffectOn = '2026-11-21';
  server.fail = false;
  server.asked = [];
});

function hook(initial: { on: string | undefined; ids: readonly string[]; enabled?: boolean }) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return renderHook((p: typeof initial) => useChargesInEffect(p.on, p.ids, p.enabled), {
    initialProps: initial,
    wrapper,
  });
}

it('gives the server answer for the date, and nothing for a charge it was not asked about', async () => {
  const { result } = hook({ on: '2026-11-21', ids: ['c1'] });
  await vi.waitFor(() => expect(result.current.inEffect('c1')).toBe(false));
  expect(result.current.inEffect('c9')).toBeUndefined();
  expect(server.asked).toEqual([{ on: '2026-11-21', ids: ['c1'] }]);
});

it('says nothing while the date changes, and asks only once it settles', async () => {
  const { result, rerender } = hook({ on: '2026-11-21', ids: ['c1'] });
  await vi.waitFor(() => expect(result.current.inEffect('c1')).toBe(false));
  // Typing a year passes through partial dates: the old answer is not shown for them, and none of them is asked.
  rerender({ on: '0002-11-21', ids: ['c1'] });
  expect(result.current.inEffect('c1')).toBeUndefined();
  rerender({ on: '2026-11-20', ids: ['c1'] });
  expect(result.current.inEffect('c1')).toBeUndefined();
  await vi.waitFor(() => expect(result.current.inEffect('c1')).toBe(true));
  expect(server.asked.map((a) => a.on)).toEqual(['2026-11-21', '2026-11-20']);
});

it('keeps the answers in while a new set of charges is asked about for the same date', async () => {
  const { result, rerender } = hook({ on: '2026-11-21', ids: ['c1'] });
  await vi.waitFor(() => expect(result.current.inEffect('c1')).toBe(false));
  rerender({ on: '2026-11-21', ids: ['c1', 'c2'] });
  expect(result.current.inEffect('c1')).toBe(false);
  await vi.waitFor(() => expect(result.current.inEffect('c2')).toBe(false));
});

it('asks about more than 100 charges in requests of at most 100', async () => {
  const ids = Array.from({ length: 101 }, (_, i) => `c${String(i).padStart(3, '0')}`);
  const { result } = hook({ on: '2026-11-21', ids });
  await vi.waitFor(() => expect(result.current.inEffect('c100')).toBe(false));
  expect(server.asked.map((a) => a.ids.length).sort((a, b) => a - b)).toEqual([1, 100]);
});

it('flags a failed check and gives no answer', async () => {
  server.fail = true;
  const { result } = hook({ on: '2026-11-21', ids: ['c1'] });
  await vi.waitFor(() => expect(result.current.checkFailed).toBe(true));
  expect(result.current.inEffect('c1')).toBeUndefined();
});

it('drops the failure flag as soon as the date changes', async () => {
  server.fail = true;
  const { result, rerender } = hook({ on: '2026-11-21', ids: ['c1'] });
  await vi.waitFor(() => expect(result.current.checkFailed).toBe(true));
  rerender({ on: '2026-11-22', ids: ['c1'] });
  expect(result.current.checkFailed).toBe(false);
});

it('asks nothing without a date, without charges, or when not enabled', async () => {
  const none = hook({ on: undefined, ids: ['c1'] });
  hook({ on: '2026-11-21', ids: [] });
  const off = hook({ on: '2026-11-21', ids: ['c1'], enabled: false });
  await new Promise((r) => setTimeout(r, 600));
  expect(server.asked).toEqual([]);
  expect(none.result.current.inEffect('c1')).toBeUndefined();
  expect(off.result.current).toMatchObject({ checkFailed: false });
  expect(off.result.current.inEffect('c1')).toBeUndefined();
});
