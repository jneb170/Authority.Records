// The list's rules are in chooser.ts and tested there. Here is what the screen itself must keep: a type is never a wall (E2,
// E7), so the blank report is reached from every state of the page; the call is carried on; and the box has the focus.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useFocusOnNavigate } from '../../../layout/useFocusOnNavigate';
import { entryChoicesQuery, type EntryChoice } from './api';

let withheld: string[] = [];
vi.mock('../../../auth/session', async (original) => ({
  ...(await original<typeof import('../../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: (_: unknown, permission: string) => !withheld.includes(permission),
}));
let typesFail = false;
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string) =>
      path === '/api/v1/entry-types/for-entry' && typesFail
        ? Promise.reject(new Error('away'))
        : Promise.resolve({ data: path === '/api/v1/calls/{id}' ? { callNumber: '26-C100' } : { types: [type] } }),
  },
}));
const { WhatHappenedScreen } = await import('./WhatHappenedScreen');

const type = {
  id: 't1',
  name: 'Other information report',
  hint: '',
  group: 'NoCrime',
  pattern: 'Information',
  charges: [],
} as unknown as EntryChoice;
const unbuilt = { ...type, id: 't2', name: 'Found property', pattern: 'FoundProperty' };

function Shell() {
  useFocusOnNavigate();
  return <Outlet />;
}

/** The screen at its address, among the pages it leads to, with the app's own focus after a navigation. */
async function open({
  types,
  callId,
  from = '/incidents/start',
}: { types?: EntryChoice[]; callId?: string; from?: string } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 60_000 } } });
  if (types) client.setQueryData(entryChoicesQuery.queryKey, { types } as never);
  const root = createRootRoute({ component: Shell });
  const page = (path: string, component: () => ReactNode) =>
    createRoute({ getParentRoute: () => root, path, component });
  const router = createRouter({
    routeTree: root.addChildren([
      page('/incidents/start', () => <WhatHappenedScreen callId={callId} />),
      page('/incidents', () => (
        <h1 tabIndex={-1} data-page-heading>
          Incidents
        </h1>
      )),
      page('/incidents/new', () => <p>The blank report</p>),
      page('/incidents/start/$typeId', () => <p>The entry page</p>),
      page('/calls', () => <p>The calls</p>),
    ]),
    history: createMemoryHistory({ initialEntries: [from] }),
  });
  render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router as never} />
    </QueryClientProvider>,
  );
  await act(() => router.load());
  return router;
}
const blank = () => screen.findByRole('link', { name: 'Start with a blank report' });

beforeEach(() => {
  withheld = [];
  typesFail = false;
});

describe('WhatHappenedScreen', () => {
  it('offers the blank report below the list, and starting from a call to who may read calls', async () => {
    await open({ types: [type] });
    expect(await blank()).toHaveAttribute('href', '/incidents/new');
    expect(screen.getByRole('link', { name: 'Start from a call' })).toBeInTheDocument();
  });

  it('does not offer the calls to somebody who may not read them', async () => {
    withheld = ['call.read'];
    await open({ types: [type] });
    await blank();
    expect(screen.queryByRole('link', { name: 'Start from a call' })).not.toBeInTheDocument();
  });

  it('is not for somebody who may not start a report', async () => {
    withheld = ['incident.write'];
    await open({ types: [type] });
    expect(await screen.findByText(/You can read incident reports but not start one/)).toBeInTheDocument();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
  });

  it('offers the blank report where the list cannot be read', async () => {
    typesFail = true;
    await open();
    expect(await blank()).toBeInTheDocument();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
  });

  it('opens the blank report directly when every type is off', async () => {
    const router = await open({ types: [] });
    expect(await screen.findByText('The blank report')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/incidents/new');
  });

  it('carries the call into whichever start is chosen, and offers no other call', async () => {
    await open({ types: [type, unbuilt], callId: 'c1' });
    expect(await blank()).toHaveAttribute('href', '/incidents/new?call=c1');
    expect(screen.getByRole('link', { name: /Other information report/ })).toHaveAttribute(
      'href',
      '/incidents/start/t1?call=c1',
    );
    // A type whose page is not built opens the blank report.
    expect(screen.getByRole('link', { name: /Found property/ })).toHaveAttribute('href', '/incidents/new?call=c1');
    expect(screen.queryByRole('link', { name: 'Start from a call' })).not.toBeInTheDocument();
    expect(await screen.findByText(/From call 26-C100/)).toBeInTheDocument();
  });
});

describe('the box of the list', () => {
  const box = () => screen.findByRole('textbox', { name: 'Find a kind of report' });

  it('has the focus when the page is reached from inside the app, the heading not taking it back', async () => {
    const router = await open({ types: [type], from: '/incidents' });
    for (let visit = 0; visit < 3; visit++) {
      await act(() => router.navigate({ to: '/incidents/start' as never }));
      await box();
      // Past the timer with which the heading takes the focus after a navigation.
      await act(() => new Promise((resolve) => setTimeout(resolve, 50)));
      expect(await box()).toHaveFocus();
      await act(() => router.navigate({ to: '/incidents' as never }));
      await waitFor(() => expect(screen.getByRole('heading', { name: 'Incidents' })).toHaveFocus());
    }
  });

  it('keeps the keys that start a report, and leaves the others to the page', async () => {
    const reachedThePage = vi.fn<(key: string) => void>();
    const listen = (e: KeyboardEvent) => reachedThePage(e.key);
    window.addEventListener('keydown', listen);
    try {
      const router = await open({ types: [type] });
      await userEvent.click(await box());
      await userEvent.keyboard('{Control>}k{/Control}');
      expect(reachedThePage).toHaveBeenCalledWith('k');
      expect(router.state.location.pathname).toBe('/incidents/start');

      await userEvent.keyboard('1');
      expect(await screen.findByText('The entry page')).toBeInTheDocument();
      expect(reachedThePage).not.toHaveBeenCalledWith('1');
      expect(router.state.location.pathname).toBe('/incidents/start/t1');
    } finally {
      window.removeEventListener('keydown', listen);
    }
  });
});
