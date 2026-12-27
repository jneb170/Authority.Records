// A tab that hears the session moved to another agency (classic B0, D17), with the API replaced: an idle tab starts
// afresh, and an editing one keeps its work under a blocking notice until the user switches back or discards. The
// work in progress is the release request's correction, a form with no prompt on leaving, and a record lock.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { activeAgencyHeaders, forgetAntiforgeryToken, unwrap } from '../api/client';
import { ApiProblem } from '../api/problems';
import type { CurrentUser } from '../auth/session';
import { TestChannel } from '../test/testChannel';
import type { ReleaseRequest } from '../features/release/api';
import { testRequest } from '../features/release/testRelease';

vi.stubGlobal('BroadcastChannel', TestChannel);
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/">{children}</a>,
  useNavigate: () => () => Promise.resolve(),
  useBlocker: () => ({ status: 'idle' }),
  useRouter: () => ({}),
  useRouterState: () => undefined,
}));
vi.mock('../auth/session', async (original) => ({
  ...(await original<typeof import('../auth/session')>()),
  useCurrentUser: () => ({ userId: 'u', permissions: ['release.read', 'release.write', 'incident.read'] }),
}));
vi.mock('../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
vi.mock('../layout/shortcuts', () => ({ useShortcuts: () => undefined, showBinding: () => '' }));
let request: ReleaseRequest;
vi.mock('../features/release/api', async (original) => ({
  ...(await original<typeof import('../features/release/api')>()),
  releaseRequestQuery: (id: string) => ({
    queryKey: ['release', 'request', id],
    queryFn: () => Promise.resolve(request),
  }),
  incidentPseudonymsQuery: (id: string) => ({ queryKey: ['release', 'pseudonyms', id], queryFn: () => [] }),
}));

const { AgencyChangedNotice } = await import('./AgencyChangedNotice');
const { ReleaseRequestScreen } = await import('../features/release/ReleaseRequestScreen');
const activeAgency = await import('../auth/activeAgency');
const { sessionEvents } = await import('../auth/sessionEvents');
const { lockEvents } = await import('../locks/lockEvents');
const { resetUnsavedChangesForTests, unsavedChanges } = await import('../components/useUnsavedGuard');

const first = { id: 'aaaaaaaa-1111-4111-8111-111111111111', name: 'First PD', code: 'FPD', isHome: true };
const second = { id: 'bbbbbbbb-2222-4222-8222-222222222222', name: 'Second PD', code: 'SPD', isHome: false };

function sessionIn(agency: typeof first): CurrentUser {
  return {
    userId: 'u',
    displayName: 'Pat Officer',
    permissions: [],
    roles: [],
    roleNames: [],
    isDemoUser: false,
    switchedOffModules: [],
    agencyId: agency.id,
    agencyName: agency.name,
    homeAgencyId: first.id,
    agencies: [first, second],
  } as unknown as CurrentUser;
}

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });

let sessionNow: typeof first;
let reads = 0;
let refuseReads = false;
let switchAnswer: (agencyId: string) => Response;
const switches: unknown[] = [];
const heard: unknown[] = [];
let otherTab: TestChannel;
let client: QueryClient;
let stopEditing = () => {};

beforeEach(() => {
  request = testRequest();
  sessionNow = second;
  reads = 0;
  refuseReads = false;
  switches.length = 0;
  heard.length = 0;
  switchAnswer = (agencyId) => json(200, sessionIn(agencyId === first.id ? first : second));
  forgetAntiforgeryToken();
  activeAgency.resetActiveAgencyForTests();
  resetUnsavedChangesForTests();
  stopEditing();
  stopEditing = () => {};
  TestChannel.queue = [];
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  vi.spyOn(client, 'clear');
  vi.spyOn(activeAgency.page, 'load').mockImplementation(() => {});
  // As main.tsx connects it.
  sessionEvents.connect({
    onSignedOut: () => {},
    onUserChanged: () => {},
    onAgencyChanged: (agencyId) => activeAgency.followAgencyChange(client, agencyId),
    onAgencyRestored: () => activeAgency.followAgencyRestored(client),
  });
  sessionEvents.setUser(undefined);
  sessionEvents.setUser('u', first.id);
  client.setQueryData(['session'], sessionIn(first));
  otherTab = new TestChannel('authority-records-session');
  otherTab.onmessage = (event) => heard.push(event.data);
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const r = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
      const path = new URL(r.url, 'http://localhost').pathname;
      if (path === '/api/v1/auth/antiforgery') return json(200, { headerName: 'X-CSRF', requestToken: 't' });
      if (path === '/api/v1/auth/me') return json(200, sessionIn(sessionNow));
      if (path === '/api/v1/things/1') {
        reads += 1;
        return refuseReads
          ? json(409, { code: 'agency-changed', status: 409, title: 'Agency changed' })
          : json(200, { name: `read ${reads}` });
      }
      if (path === '/api/v1/auth/active-agency' && r.method === 'PUT') {
        const body = (await r.json()) as { agencyId: string };
        switches.push(body);
        return switchAnswer(body.agencyId);
      }
      return json(404, { code: 'not-found', status: 404 });
    }),
  );
});
afterEach(() => {
  otherTab.close(); // not the session's own channel, which sessionEvents opens once for the file
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  vi.stubGlobal('BroadcastChannel', TestChannel);
});

function mount(children?: ReactNode) {
  return render(
    <QueryClientProvider client={client}>
      {children}
      <AgencyChangedNotice user={sessionIn(first)} />
    </QueryClientProvider>,
  );
}

/** Another tab switched the session to Second PD. */
function anotherTabSwitched(to = second) {
  act(() => {
    otherTab.postMessage({ type: 'agency-changed', userId: 'u', agencyId: to.id });
    TestChannel.deliverAll();
  });
}

/** The release request open with its correction typed into: a form that has no prompt on leaving. */
async function typeACorrection() {
  const user = userEvent.setup();
  mount(<ReleaseRequestScreen id={request.id} />);
  await user.click(await screen.findByRole('button', { name: 'Correct details' }));
  const contact = await screen.findByRole('textbox', { name: 'Contact details' });
  await user.clear(contact);
  await user.type(contact, 'avery@example.com');
  await waitFor(() => expect(unsavedChanges.any()).toBe(true));
  return { user, contact };
}

describe('a tab that hears another tab switched (D17)', () => {
  it('starts afresh at the user’s start when it is not editing, with nothing cached', () => {
    mount();
    anotherTabSwitched();
    expect(client.clear).toHaveBeenCalled();
    expect(activeAgency.page.load).toHaveBeenCalledWith('/app/start');
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('keeps typed input on screen under the notice when it is editing, a form with no prompt included', async () => {
    const { contact } = await typeACorrection();
    anotherTabSwitched();

    const notice = await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' });
    expect(notice).toHaveTextContent('This page was opened in First PD');
    expect(notice).toHaveTextContent('Nothing here can be saved until the session is back in First PD.');
    expect(activeAgency.page.load).not.toHaveBeenCalled();
    expect(client.clear).not.toHaveBeenCalled();
    expect(contact).toHaveValue('avery@example.com');
    // The choice that loses nothing has the focus.
    expect(within(notice).getByRole('button', { name: 'Switch back to First PD' })).toHaveFocus();
    expect((await axe(document.body)).violations).toEqual([]);
  });

  it('cannot be dismissed with Escape: only a choice closes it', async () => {
    const { user } = await typeACorrection();
    anotherTabSwitched();
    await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' });
    await user.keyboard('{Escape}');
    expect(screen.getByRole('alertdialog', { name: 'Your session is now working in Second PD' })).toBeInTheDocument();
  });

  it("switches back to the page's agency, tells the other tabs, and keeps the form", async () => {
    const { user, contact } = await typeACorrection();
    anotherTabSwitched();
    const notice = await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' });

    await user.click(within(notice).getByRole('button', { name: 'Switch back to First PD' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(switches).toEqual([{ agencyId: first.id }]);
    act(() => TestChannel.deliverAll());
    expect(heard).toEqual([{ type: 'agency-changed', userId: 'u', agencyId: first.id }]);
    expect(contact).toHaveValue('avery@example.com');
    expect(activeAgency.page.load).not.toHaveBeenCalled();
    expect(client.clear).not.toHaveBeenCalled();
    // Every request still states the page's agency, which is the session's again.
    expect(sessionEvents.currentAgencyId).toBe(first.id);
  });

  it('discards and starts afresh where the session is', async () => {
    const { user } = await typeACorrection();
    anotherTabSwitched();
    const notice = await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' });

    await user.click(within(notice).getByRole('button', { name: 'Discard and continue in Second PD' }));
    expect(switches).toEqual([]);
    expect(client.clear).toHaveBeenCalled();
    expect(activeAgency.page.load).toHaveBeenCalledWith('/app/start');
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it("offers only to discard when the page's agency is no longer the user's", async () => {
    switchAnswer = () => json(404, { code: 'not-found', status: 404 });
    const { user } = await typeACorrection();
    anotherTabSwitched();
    const notice = await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' });

    await user.click(within(notice).getByRole('button', { name: 'Switch back to First PD' }));
    expect(await within(notice).findByText(/You cannot work in First PD now/)).toBeInTheDocument();
    expect(within(notice).queryByRole('button', { name: 'Switch back to First PD' })).toBeNull();
    expect(within(notice).getByRole('button', { name: 'Discard and continue in Second PD' })).toHaveFocus();
    expect(activeAgency.page.load).not.toHaveBeenCalled();
  });

  it('closes on its own when another tab switches the session back', async () => {
    await typeACorrection();
    anotherTabSwitched();
    await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' });
    sessionNow = first;
    anotherTabSwitched(first);
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(activeAgency.page.load).not.toHaveBeenCalled();
  });
});

/** A record read through the client, as a screen reads it: its error, if any, takes the place of the record. */
function Thing({ retry }: { retry?: false }) {
  const { data, error } = useQuery({
    queryKey: ['thing'],
    ...(retry === false ? { retry } : {}),
    queryFn: () =>
      unwrap(async () => {
        const response = await fetch('/api/v1/things/1', { headers: activeAgencyHeaders() });
        const body = (await response.json()) as { name: string };
        return response.ok ? { data: body, response } : { error: body, response };
      }),
  });
  if (error) return <p>Could not load the thing</p>;
  return <p>{data ? data.name : 'Loading'}</p>;
}

describe('a tab that learns late (D17)', () => {
  it('keeps a record whose refetch is refused while editing, sends nothing more, and reads it again after Switch back', async () => {
    // The query defaults main.tsx applies.
    client = new QueryClient({
      defaultOptions: {
        queries: { retry: activeAgency.retryQuery(() => false), retryDelay: activeAgency.retryQueryDelay },
      },
    });
    vi.spyOn(client, 'clear');
    client.setQueryData(['session'], sessionIn(first));
    const user = userEvent.setup();
    mount(<Thing />);
    expect(await screen.findByText('read 1')).toBeInTheDocument();
    act(() => {
      stopEditing = lockEvents.holdWhileEditing('/api/v1/incidents/1', async () => undefined);
    });

    // The classic header moved the session (no broadcast); the tab's next read is refused.
    refuseReads = true;
    // Not awaited: the refused read waits for the user's choice.
    act(() => void client.invalidateQueries({ queryKey: ['thing'] }));
    const notice = await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' });
    expect(screen.getByText('read 1')).toBeInTheDocument();
    expect(screen.queryByText('Could not load the thing')).toBeNull();
    expect(reads).toBe(2); // the refused read is not sent again while the user chooses

    refuseReads = false;
    await user.click(within(notice).getByRole('button', { name: 'Switch back to First PD' }));
    expect(await screen.findByText('read 3')).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).toBeNull();
    expect(activeAgency.page.load).not.toHaveBeenCalled();
  });

  it('reads again after Switch back a query of its own retry rule, which shows the refusal as its error meanwhile', async () => {
    client = new QueryClient({
      defaultOptions: {
        queries: { retry: activeAgency.retryQuery(() => false), retryDelay: activeAgency.retryQueryDelay },
      },
    });
    vi.spyOn(client, 'clear');
    client.setQueryData(['session'], sessionIn(first));
    const user = userEvent.setup();
    mount(<Thing retry={false} />);
    expect(await screen.findByText('read 1')).toBeInTheDocument();
    act(() => {
      stopEditing = lockEvents.holdWhileEditing('/api/v1/incidents/1', async () => undefined);
    });
    refuseReads = true;
    await act(() => client.invalidateQueries({ queryKey: ['thing'] }));
    const notice = await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' });
    expect(screen.getByText('Could not load the thing')).toBeInTheDocument();

    refuseReads = false;
    await user.click(within(notice).getByRole('button', { name: 'Switch back to First PD' }));
    expect(await screen.findByText('read 3')).toBeInTheDocument();
  });

  it('lets other failures fail as before', () => {
    const retry = activeAgency.retryQuery(() => false);
    expect(retry(0, new ApiProblem(409, { status: 409, code: 'concurrency' }))).toBe(false);
    expect(retry(5, new ApiProblem(409, { status: 409, code: 'agency-changed' }))).toBe(true);
    expect(activeAgency.retryQueryDelay(1, new ApiProblem(500, { status: 500 }))).toBe(2000);
  });

  it('shows the notice on a 409 agency-changed while it edits under a record lock, and restarts when idle', async () => {
    mount();
    act(() => {
      stopEditing = lockEvents.holdWhileEditing('/api/v1/incidents/1', async () => undefined);
    });
    act(() => sessionEvents.reportProblem(new ApiProblem(409, { status: 409, code: 'agency-changed' }), '/api/v1/x'));
    expect(await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' })).toBeVisible();
    expect(activeAgency.page.load).not.toHaveBeenCalled();
  });

  it('refuses a switch while the page shows something once', async () => {
    function Once() {
      activeAgency.useShownOnce();
      return null;
    }
    render(<Once />);
    await expect(activeAgency.switchAgency(client, second.id)).rejects.toThrow('shows something only once');
    expect(activeAgency.page.load).not.toHaveBeenCalled();
  });

  it('says what Discard loses when it also shows something once', async () => {
    function Once() {
      activeAgency.useShownOnce();
      return null;
    }
    mount();
    render(<Once />);
    act(() => {
      stopEditing = lockEvents.holdWhileEditing('/api/v1/incidents/1', async () => undefined);
    });
    anotherTabSwitched();
    const notice = await screen.findByRole('alertdialog', { name: 'Your session is now working in Second PD' });
    expect(notice).toHaveTextContent('which discarding loses');
  });

  it('waits, asking nothing, while the page shows something once, and starts afresh where the user goes next', () => {
    function Once() {
      activeAgency.useShownOnce();
      return <p>Harbor-Lantern-Quiet-42</p>;
    }
    const page = render(<Once />);
    anotherTabSwitched();
    expect(activeAgency.page.load).not.toHaveBeenCalled();
    expect(client.clear).not.toHaveBeenCalled();
    expect(screen.queryByRole('alertdialog')).toBeNull();

    page.unmount();
    expect(client.clear).toHaveBeenCalledTimes(1);
    expect(activeAgency.page.load).toHaveBeenCalledExactlyOnceWith(window.location.href);
  });

  it('does not start afresh after something shown once when the session is back, or never moved', () => {
    function Once() {
      activeAgency.useShownOnce();
      return null;
    }
    render(<Once />).unmount();
    expect(activeAgency.page.load).not.toHaveBeenCalled();

    const page = render(<Once />);
    anotherTabSwitched();
    act(() => activeAgency.followAgencyRestored(client));
    page.unmount();
    expect(activeAgency.page.load).not.toHaveBeenCalled();
  });

  it('restarts once, whatever else arrives while the page loads afresh', () => {
    mount();
    anotherTabSwitched();
    act(() => sessionEvents.reportProblem(new ApiProblem(409, { status: 409, code: 'agency-changed' }), '/api/v1/x'));
    expect(activeAgency.page.load).toHaveBeenCalledTimes(1);
  });
});
