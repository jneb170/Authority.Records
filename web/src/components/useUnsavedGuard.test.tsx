// The one unsaved-changes hook (classic B0, D17): a form's typed input is reported to the page, and the browser's own
// question on closing the tab is asked as before, except after the user chose to discard (the agency notice).
import {
  createBrowserHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import { render, renderHook, screen } from '@testing-library/react';
import { resetUnsavedChangesForTests, unsavedChanges, useReportUnsaved, useUnsavedGuard } from './useUnsavedGuard';

afterEach(() => resetUnsavedChangesForTests());

function mountForm(unsaved: boolean) {
  const root = createRootRoute({ component: () => <Outlet /> });
  const form = createRoute({
    getParentRoute: () => root,
    path: '/',
    component: function Form() {
      useUnsavedGuard(unsaved);
      return <h1>Form</h1>;
    },
  });
  // The test page's address is /app/ (vite.config.ts), as the app's is.
  const router = createRouter({
    routeTree: root.addChildren([form]),
    basepath: '/app',
    history: createBrowserHistory(),
  });
  return render(<RouterProvider router={router} />);
}

/** True when the browser would ask before the tab closes. */
function asksOnUnload(): boolean {
  const event = new Event('beforeunload', { cancelable: true });
  window.dispatchEvent(event);
  return event.defaultPrevented;
}

describe('useUnsavedGuard', () => {
  it('reports typed input and asks before the tab closes, until the user chose to leave without saving', async () => {
    const view = mountForm(true);
    await screen.findByRole('heading', { name: 'Form' });
    expect(unsavedChanges.any()).toBe(true);
    expect(asksOnUnload()).toBe(true);

    unsavedChanges.leaveWithoutAsking();
    expect(asksOnUnload()).toBe(false);
    view.unmount();
    expect(unsavedChanges.any()).toBe(false);
  });

  it('reports nothing and asks nothing for a form with nothing typed', async () => {
    mountForm(false);
    await screen.findByRole('heading', { name: 'Form' });
    expect(unsavedChanges.any()).toBe(false);
    expect(asksOnUnload()).toBe(false);
  });
});

describe('useReportUnsaved', () => {
  it('reports while there is typed input, tells the listeners, and never asks on closing the tab', () => {
    const heard = vi.fn();
    const stop = unsavedChanges.subscribe(heard);
    const first = renderHook(({ unsaved }) => useReportUnsaved(unsaved), { initialProps: { unsaved: true } });
    const second = renderHook(() => useReportUnsaved(true));
    expect(unsavedChanges.any()).toBe(true);
    expect(asksOnUnload()).toBe(false);

    first.rerender({ unsaved: false });
    expect(unsavedChanges.any()).toBe(true); // the second form still holds input
    second.unmount();
    expect(unsavedChanges.any()).toBe(false);
    expect(heard).toHaveBeenCalledTimes(4);
    stop();
  });
});
