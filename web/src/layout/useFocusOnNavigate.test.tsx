// Focus after navigation: a new page's heading takes focus; a navigation that stays on the same path (a replace that
// clears a notice from history state) leaves focus where the screen put it.
import { useEffect, useRef } from 'react';
import { act, render, screen, waitFor } from '@testing-library/react';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
  useNavigate,
  useRouterState,
} from '@tanstack/react-router';
import { claimFocus } from './focusHeading';
import { useFocusOnNavigate } from './useFocusOnNavigate';

declare module '@tanstack/react-router' {
  interface HistoryState {
    testNotice?: string;
  }
}

function Shell() {
  useFocusOnNavigate();
  return <Outlet />;
}

/** As NameListScreen: a notice in history state is shown, cleared from the entry by a replace, then claims focus. */
function ListScreen() {
  const navigate = useNavigate();
  const notice = useRouterState({ select: (s) => s.location.state.testNotice });
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (notice !== undefined)
      void navigate({ to: '/list', state: {}, replace: true }).then(() => claimFocus(ref.current));
  }, [notice, navigate]);
  return (
    <>
      <h1 tabIndex={-1} data-page-heading>
        List
      </h1>
      <div ref={ref} tabIndex={-1}>
        Notice
      </div>
    </>
  );
}

function setUp() {
  const root = createRootRoute({ component: Shell });
  const list = createRoute({ getParentRoute: () => root, path: '/list', component: ListScreen });
  const other = createRoute({
    getParentRoute: () => root,
    path: '/other',
    component: () => (
      <h1 tabIndex={-1} data-page-heading>
        Other
      </h1>
    ),
  });
  const router = createRouter({
    routeTree: root.addChildren([list, other]),
    history: createMemoryHistory({ initialEntries: ['/other'] }),
  });
  render(<RouterProvider router={router} />);
  return router;
}

/** Lets the hook's zero-delay timer, and any later one, run. */
const settle = () => act(() => new Promise((resolve) => setTimeout(resolve, 50)));

describe('useFocusOnNavigate', () => {
  it("focuses a new page's heading", async () => {
    const router = setUp();
    await screen.findByRole('heading', { name: 'Other' });
    await act(() => router.navigate({ to: '/list' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'List' })).toHaveFocus());
  });

  it('leaves focus on a notice the screen focused after a replace on the same path', async () => {
    const router = setUp();
    await screen.findByRole('heading', { name: 'Other' });
    await act(() => router.navigate({ to: '/list', state: { testNotice: 'Deleted' } }));
    await waitFor(() => expect(screen.getByText('Notice')).toHaveFocus());
    await settle();
    expect(screen.getByText('Notice')).toHaveFocus();
  });

  it('does not move focus for a navigation that stays on the same path', async () => {
    const router = setUp();
    await screen.findByRole('heading', { name: 'Other' });
    await act(() => router.navigate({ to: '/list' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'List' })).toHaveFocus());
    screen.getByText('Notice').focus();
    await act(() => router.navigate({ to: '/list', replace: true }));
    await settle();
    expect(screen.getByText('Notice')).toHaveFocus();
  });
});
