// A secret shown once (a temporary password) lives in the screen's state alone: what every screen that shows one is held to.
import type { QueryClient } from '@tanstack/react-query';
import { expect, vi } from 'vitest';

/** Every console call from now on, passed through as usual, for `expectSecretKeptNowhere`. */
export function watchConsole(): unknown[][] {
  const calls: unknown[][] = [];
  for (const method of ['log', 'info', 'warn', 'error', 'debug'] as const) {
    const original = console[method].bind(console);
    vi.spyOn(console, method).mockImplementation((...args: unknown[]) => {
      calls.push(args);
      original(...args);
    });
  }
  return calls;
}

/** The secret is in no query or mutation cache, browser storage, address or console line. */
export function expectSecretKeptNowhere(secret: string, client: QueryClient, consoleCalls: unknown[][]) {
  const cached = JSON.stringify(
    client
      .getQueryCache()
      .getAll()
      .map((q) => [q.queryKey, q.state.data]),
  );
  expect(cached).not.toContain(secret);
  expect(client.getMutationCache().getAll()).toEqual([]);
  expect(JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage })).not.toContain(secret);
  expect(window.location.href).not.toContain(secret);
  expect(JSON.stringify(consoleCalls)).not.toContain(secret);
}
