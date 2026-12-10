// The lock screen (roadmap 1.5 PR 3b): the cover over the whole page, how it unlocks, and what it keeps.
import { useState } from 'react';
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../api/problems';
import { retryQuery, retryQueryDelay } from '../auth/activeAgency';
import type { CurrentUser } from '../auth/session';
import { sessionEvents } from '../auth/sessionEvents';
import { lockedNavigationBlocker, startSessionLock, type SessionStatus } from '../auth/sessionLock';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { FormDialog } from '../components/FormDialog';
import { TextField } from '../components/fields';
import { flush, harness, minute, serverStart, status } from '../test/sessionLockHarness';
import { TestChannel } from '../test/testChannel';
import { LockScreen, lockedTitle } from './LockScreen';

vi.stubGlobal('BroadcastChannel', TestChannel);

const user = { userId: 'user-a', displayName: 'Pat Officer', email: 'pat@example.com' } as CurrentUser;

/** A screen with a form, and a dialog it may have open, under the lock screen. */
function Page({ dialogOpen }: { dialogOpen: boolean }) {
  const [text, setText] = useState('');
  return (
    <main>
      <h1>Incident 2026-000123</h1>
      <TextField label="Narrative" multiline value={text} onChange={setText} />
      <FormDialog isOpen={dialogOpen} title="Add a person" onCancel={() => {}}>
        <TextField label="Last name" />
      </FormDialog>
    </main>
  );
}

const stops: (() => void)[] = [];
afterEach(() => {
  sessionEvents.setUser(undefined);
  stops.splice(0).forEach((stop) => stop());
  document.title = '';
});

function mount(answers: SessionStatus[], { dialogOpen = false } = {}) {
  sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
  sessionEvents.setUser(undefined);
  sessionEvents.setUser('user-a', 'agency-a');
  const h = harness(answers);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <Page dialogOpen={dialogOpen} />
      <LockScreen user={user} />
    </QueryClientProvider>,
  );
  stops.push(startSessionLock(h.deps));
  return { h, ...view };
}

const lockScreen = () => screen.findByRole('dialog', { name: 'Session locked' });

describe('LockScreen', () => {
  it('covers at the lock time after asking the server, hides the whole page, and gives it back as it was', async () => {
    const { h, container } = mount([status(10 * minute)]);
    document.title = 'Incident 2026-000123 — Authority Records';
    await userEvent.type(screen.getByRole('textbox', { name: 'Narrative' }), 'Unsaved words');
    expect(screen.queryByRole('dialog', { name: 'Session locked' })).toBeNull();

    // At the lock time the page asks, and the server says locked.
    h.deps.readStatus.mockResolvedValue(status(10 * minute, 'locked', serverStart + 10 * minute));
    await act(async () => {
      h.advance(8 * minute);
      await flush();
      h.advance(2 * minute);
      await flush();
    });
    const dialog = await lockScreen();
    expect(within(dialog).getByText('Pat Officer')).toBeInTheDocument();
    // Everything else is hidden from sight, from the keyboard and from assistive technology; the title drops the
    // record's number.
    expect(container).toHaveAttribute('inert');
    expect(container).toHaveAttribute('aria-hidden', 'true');
    expect(container).toHaveAttribute('data-session-hidden');
    expect(document.title).toBe(lockedTitle);
    expect(screen.queryByRole('textbox', { name: 'Narrative' })).toBeNull();

    // A screen that sets its title while locked does not show it until the unlock.
    document.title = 'Incident 2026-000124 — Authority Records';
    await waitFor(() => expect(document.title).toBe(lockedTitle));

    await userEvent.type(within(dialog).getByLabelText(/Password/), 'the password');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Unlock' }));
    expect(h.deps.reauthenticate).toHaveBeenCalledWith('the password', null);
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Session locked' })).toBeNull());
    expect(container).not.toHaveAttribute('inert');
    expect(container).not.toHaveAttribute('aria-hidden');
    expect(container).not.toHaveAttribute('data-session-hidden');
    expect(document.title).toBe('Incident 2026-000124 — Authority Records');
    // The unsaved work is still there.
    expect(screen.getByRole('textbox', { name: 'Narrative' })).toHaveValue('Unsaved words');
  });

  it('hides a dialog open at the lock as well, and leaves it open and modal after the unlock', async () => {
    const { h } = mount([status(30 * minute)], { dialogOpen: true });
    const formDialog = await screen.findByRole('dialog', { name: 'Add a person' });
    const formLayer = [...document.body.children].find((child) => child.contains(formDialog));
    expect(formLayer).toBeDefined();

    h.deps.readStatus.mockResolvedValue(status(0, 'locked', serverStart + 30 * minute));
    act(() => sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/x'));
    const dialog = await lockScreen();
    expect(formLayer).toHaveAttribute('inert');
    expect(formLayer).toHaveAttribute('aria-hidden', 'true');
    expect(formLayer).toHaveAttribute('data-session-hidden');
    // The lock screen is the top layer, and not hidden.
    const lockLayer = [...document.body.children].find((child) => child.contains(dialog));
    expect(lockLayer).not.toHaveAttribute('inert');
    expect(lockLayer).not.toHaveAttribute('data-session-hidden');

    await userEvent.type(within(dialog).getByLabelText(/Password/), 'the password');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Unlock' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Session locked' })).toBeNull());
    expect(formLayer).not.toHaveAttribute('data-session-hidden');
    expect(formLayer).not.toHaveAttribute('inert');
    expect(screen.getByRole('dialog', { name: 'Add a person' })).toBeInTheDocument();
  });

  it('stays usable when a modal opens while locked, and keeps that modal hidden', async () => {
    const { h, rerender } = mount([status(30 * minute)]);
    h.deps.readStatus.mockResolvedValue(status(0, 'locked', serverStart + 30 * minute));
    act(() => sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/x'));
    await lockScreen();
    // A prompt opens under the lock (a screen's "Leave without saving?", a notice on a timer).
    rerender(
      <QueryClientProvider client={new QueryClient()}>
        <ConfirmDialog
          isOpen
          title="Leave without saving?"
          confirmLabel="Leave"
          onConfirm={() => {}}
          onCancel={() => {}}
        />
        <LockScreen user={user} />
      </QueryClientProvider>,
    );
    const prompt = await screen.findByRole('alertdialog', { name: 'Leave without saving?', hidden: true });
    const promptLayer = [...document.body.children].find((child) => child.contains(prompt));
    await waitFor(() => expect(promptLayer).toHaveAttribute('data-session-hidden'));
    expect(promptLayer).toHaveAttribute('inert');
    // The lock screen is not made inert or hidden by the prompt's modal, and can still be unlocked.
    const lock = screen.getByRole('dialog', { name: 'Session locked' });
    const lockLayer = [...document.body.children].find((child) => child.contains(lock));
    expect(lockLayer).not.toHaveAttribute('inert');
    expect(lockLayer).not.toHaveAttribute('aria-hidden');
    expect(lock).not.toHaveAttribute('aria-hidden');
    await userEvent.type(within(lock).getByLabelText(/Password/), 'the password');
    await userEvent.click(within(lock).getByRole('button', { name: 'Unlock' }));
    expect(h.deps.reauthenticate).toHaveBeenCalledWith('the password', null);
  });

  it('does not navigate while locked, and lets a signed-out page go to sign-in', async () => {
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-a', 'agency-a');
    const root = createRootRoute({ component: () => <Outlet /> });
    const form = createRoute({ getParentRoute: () => root, path: '/incidents/new', component: () => <h1>Form</h1> });
    const list = createRoute({ getParentRoute: () => root, path: '/incidents', component: () => <h1>List</h1> });
    const router = createRouter({
      routeTree: root.addChildren([form, list]),
      basepath: '/app',
      history: createMemoryHistory({ initialEntries: ['/app/incidents', '/app/incidents/new'] }),
    });
    const unblock = router.history.block(lockedNavigationBlocker);
    try {
      render(<RouterProvider router={router} />);
      expect(await screen.findByRole('heading', { name: 'Form' })).toBeInTheDocument();
      const h = harness([status(0, 'locked')]);
      stops.push(startSessionLock(h.deps));
      await act(flush);

      // A blocked navigation never settles, so it is not awaited. (The browser's Back is blocked by the same blocker
      // through the browser history's popstate: web/e2e/session-lock.spec.ts.)
      act(() => void router.navigate({ to: '/incidents' }));
      await act(flush);
      expect(screen.getByRole('heading', { name: 'Form', hidden: true })).toBeInTheDocument();
      expect(screen.queryByRole('heading', { name: 'List', hidden: true })).toBeNull();

      // Signed out (the end, or "Sign out" on the lock screen): the way out is open.
      sessionEvents.setUser(undefined);
      act(() => void router.navigate({ to: '/incidents' }));
      expect(await screen.findByRole('heading', { name: 'List', hidden: true })).toBeInTheDocument();
    } finally {
      unblock();
    }
  });

  it('asks for the code from 30 minutes of inactivity, and shows the field the server asks for', async () => {
    mount([status(0, 'locked', serverStart, { unlockNeedsCode: true })]);
    const dialog = await lockScreen();
    expect(within(dialog).getByText(/away 30 minutes or more/)).toBeInTheDocument();
    expect(within(dialog).getByLabelText(/Password/)).toHaveFocus();
    expect(within(dialog).getByLabelText(/Authenticator or recovery code/)).toBeInTheDocument();
    // The lock screen's own layer (what other tests left on the body is not this screen's).
    const lockLayer = [...document.body.children].find((child) => child.contains(dialog));
    expect((await axe(lockLayer as HTMLElement)).violations).toEqual([]);
  });

  it('asks only for the password before 30 minutes, and adds the code when the server wants it', async () => {
    const { h } = mount([status(0, 'locked')]);
    const dialog = await lockScreen();
    expect(within(dialog).queryByLabelText(/Authenticator or recovery code/)).toBeNull();

    h.deps.reauthenticate.mockRejectedValueOnce(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        errors: { Code: ['Enter the code from your authenticator app, or a recovery code.'] },
      }),
    );
    h.deps.readStatus.mockResolvedValue(status(0, 'locked', serverStart + 30 * minute, { unlockNeedsCode: true }));
    await userEvent.type(within(dialog).getByLabelText(/Password/), 'the password');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Unlock' }));
    const code = await within(dialog).findByLabelText(/Authenticator or recovery code/);
    expect(code).toHaveAccessibleDescription(/Enter the code from your authenticator app/);
    // Nothing typed is kept after a refusal.
    expect(within(dialog).getByLabelText(/Password/)).toHaveValue('');
  });

  it('sends the code the server asked for even when the read after the refusal could not say it is needed', async () => {
    const { h } = mount([status(0, 'locked')]);
    const dialog = await lockScreen();
    h.deps.reauthenticate.mockRejectedValueOnce(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        errors: { Code: ['Enter the code from your authenticator app, or a recovery code.'] },
      }),
    );
    // The read that follows the refusal fails: the page still believes only the password is needed.
    h.deps.readStatus.mockRejectedValue(new TypeError('Failed to fetch'));
    await userEvent.type(within(dialog).getByLabelText(/Password/), 'the password');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Unlock' }));
    await userEvent.type(await within(dialog).findByLabelText(/Authenticator or recovery code/), '123456');
    await userEvent.type(within(dialog).getByLabelText(/Password/), 'the password');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Unlock' }));
    expect(h.deps.reauthenticate).toHaveBeenLastCalledWith('the password', '123456');
  });

  it("shows the server's words for a password or code not accepted, and keeps the cover", async () => {
    const { h } = mount([status(0, 'locked')]);
    const dialog = await lockScreen();
    h.deps.reauthenticate.mockRejectedValueOnce(
      new ApiProblem(401, {
        status: 401,
        code: 'sign-in-failed',
        title: 'Not accepted',
        detail: 'That password or code was not accepted.',
      }),
    );
    await userEvent.type(within(dialog).getByLabelText(/Password/), 'wrong');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Unlock' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('That password or code was not accepted.');
    expect(screen.getByRole('dialog', { name: 'Session locked' })).toBeInTheDocument();
    expect(within(dialog).getByLabelText(/Password/)).toHaveFocus();
  });

  it('unlocks a demo session with Continue, sending neither password nor code', async () => {
    const { h } = mount([status(0, 'locked', serverStart, { demo: true, unlockNeedsCode: true })]);
    const dialog = await lockScreen();
    expect(within(dialog).queryByLabelText(/Password/)).toBeNull();
    const proceed = within(dialog).getByRole('button', { name: 'Continue' });
    expect(proceed).toHaveFocus();
    await userEvent.click(proceed);
    expect(h.deps.reauthenticate).toHaveBeenCalledWith(null, null);
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Session locked' })).toBeNull());
  });

  it('offers only signing out when nothing on the screen can unlock the session', async () => {
    mount([status(0, 'locked', serverStart, { unlockNeedsCode: true, canUnlock: false })]);
    const dialog = await lockScreen();
    expect(within(dialog).getByText(/this account has no authenticator/)).toBeInTheDocument();
    expect(within(dialog).queryByLabelText(/Password/)).toBeNull();
    expect(within(dialog).getByRole('button', { name: 'Sign out and sign in again' })).toBeInTheDocument();
  });

  it('a session-locked answer to any request covers the page and never signs out', async () => {
    const onSignedOut = vi.fn();
    const { h } = mount([status(30 * minute)]);
    sessionEvents.connect({ onSignedOut, onUserChanged: () => {}, onAgencyChanged: () => {} });
    await act(flush);
    h.deps.readStatus.mockResolvedValue(status(0, 'locked'));
    act(() =>
      sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/incidents'),
    );
    await lockScreen();
    expect(onSignedOut).not.toHaveBeenCalled();
    expect(sessionEvents.currentUserId).toBe('user-a');
  });

  it('keeps a read refused while locked waiting with its data, and reads it again after the unlock', async () => {
    sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
    sessionEvents.setUser(undefined);
    sessionEvents.setUser('user-a', 'agency-a');
    let reads = 0;
    let serverLocked = false;
    // A screen whose read shows its error in place of its content, under the app's retry rule (main.tsx).
    function Screen() {
      const { data, isError } = useQuery({
        queryKey: ['thing'],
        queryFn: async () => {
          reads++;
          if (serverLocked) throw new ApiProblem(401, { status: 401, code: 'session-locked' });
          return `version ${reads}`;
        },
      });
      return <p data-testid="screen">{isError ? 'error' : data}</p>;
    }
    const h = harness([status(30 * minute)]);
    const client = new QueryClient({
      defaultOptions: { queries: { retry: retryQuery(() => false), retryDelay: retryQueryDelay } },
    });
    render(
      <QueryClientProvider client={client}>
        <Screen />
        <LockScreen user={user} />
      </QueryClientProvider>,
    );
    stops.push(startSessionLock(h.deps));
    await waitFor(() => expect(screen.getByTestId('screen')).toHaveTextContent('version 1'));

    // Locked: a read made meanwhile (a refetch on focus) is refused, and waits with the data it had.
    serverLocked = true;
    h.deps.readStatus.mockResolvedValue(status(0, 'locked', serverStart + 30 * minute));
    act(() => sessionEvents.reportProblem(new ApiProblem(401, { status: 401, code: 'session-locked' }), '/api/v1/x'));
    const dialog = await lockScreen();
    void client.refetchQueries({ queryKey: ['thing'] });
    await waitFor(() => expect(reads).toBe(2));
    await act(flush);
    expect(screen.getByTestId('screen')).toHaveTextContent('version 1');
    expect(client.getQueryState(['thing'])?.fetchStatus).toBe('fetching');

    // Unlocked: the read is made again.
    serverLocked = false;
    await userEvent.type(within(dialog).getByLabelText(/Password/), 'the password');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Unlock' }));
    await waitFor(() => expect(screen.getByTestId('screen')).toHaveTextContent('version 3'));
  });

  it('says so when the server cannot be reached past the lock time, and asks again on Try again', async () => {
    const { h } = mount([status(minute)]);
    await act(flush);
    h.deps.readStatus.mockRejectedValue(new TypeError('Failed to fetch'));
    await act(async () => {
      h.advance(minute);
      await flush();
    });
    const dialog = await lockScreen();
    expect(within(dialog).getByText('Cannot reach the server')).toBeInTheDocument();

    h.deps.readStatus.mockResolvedValue(status(minute, 'locked', serverStart + 2 * minute));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Try again' }));
    expect(await within(dialog).findByLabelText(/Password/)).toBeInTheDocument();
  });
});
