// The demo's banner and its change of role (auth/demoRole.ts), with the API replaced. The server decides which roles there are and
// signs the visitor in to the other account; the page asks first, never while this tab is editing, and starts afresh only after
// the server agreed.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import { forgetAntiforgeryToken } from '../api/client';
import { page, resetActiveAgencyForTests } from '../auth/activeAgency';
import { signInOptionsQuery, type CurrentUser } from '../auth/session';
import { sessionEvents } from '../auth/sessionEvents';
import { TemporaryPassword } from '../components/TemporaryPassword';
import { resetUnsavedChangesForTests, useReportUnsaved } from '../components/useUnsavedGuard';
import { lockEvents } from '../locks/lockEvents';
import { DemoBanner, pageAfterRoleChange } from './DemoBanner';

const demoRoles = [
  { key: 'supervisor', name: 'Supervisor', description: 'Reviews reports.' },
  { key: 'patrol', name: 'Patrol officer', description: 'Writes reports.' },
  { key: 'records', name: 'Records clerk', description: 'Answers requests.' },
];

const visitor = (demoRole: string | null, permissions: string[], userId = `visitor-${demoRole}`): CurrentUser =>
  ({ userId, isDemoUser: true, demoRole, permissions, roles: [], switchedOffModules: [] }) as unknown as CurrentUser;

const supervisor = visitor('supervisor', ['records.read', 'name.read', 'name.merge']);
const clerk = visitor('records', ['records.read', 'name.read']);

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });

// What happened, in order: the request, the cache, the broadcast, the load.
let order: string[];
let asked: unknown[];
let answer: () => Response;
let done = () => {};

beforeEach(() => {
  order = [];
  asked = [];
  answer = () => json(200, clerk);
  forgetAntiforgeryToken();
  resetActiveAgencyForTests();
  resetUnsavedChangesForTests();
  window.history.replaceState(null, '', '/app/names?status=open');
  vi.spyOn(page, 'load').mockImplementation(() => void order.push('load'));
  vi.spyOn(sessionEvents, 'announceChangedUser').mockImplementation(() => void order.push('broadcast'));
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
      const path = new URL(request.url, 'http://localhost').pathname;
      if (path === '/api/v1/auth/antiforgery') return json(200, { headerName: 'X-CSRF', requestToken: 't' });
      if (path === '/api/v1/auth/demo-role' && request.method === 'PUT') {
        order.push('request');
        asked.push(await request.json());
        return answer();
      }
      return json(404, { code: 'not-found', status: 404 });
    }),
  );
});
afterEach(() => {
  done();
  done = () => {};
  window.history.replaceState(null, '', '/');
  document.documentElement.style.visibility = '';
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function show(user: CurrentUser = supervisor, roles: typeof demoRoles = demoRoles) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(signInOptionsQuery.queryKey, { demoSignIn: true, demoRoles: roles } as never);
  vi.spyOn(client, 'clear').mockImplementation(() => void order.push('clear'));
  return render(
    <QueryClientProvider client={client}>
      <DemoBanner user={user} pathname="/names" search={{ status: 'open' }} />
    </QueryClientProvider>,
  );
}

const switchButton = () => screen.getByRole('button', { name: 'Switch role' });

async function openSwitch(user = userEvent.setup()) {
  await user.click(switchButton());
  return { user, dialog: within(await screen.findByRole('dialog', { name: 'Switch role' })) };
}

describe('the banner', () => {
  it('says it is the demo and which role the visitor has', async () => {
    const { container } = show();
    expect(screen.getByRole('status')).toHaveTextContent('Demo: you are a supervisor at a fictional agency.');
    expect(screen.getByRole('status')).toHaveTextContent('All people and records are made up.');
    expect((await axe(container)).violations).toEqual([]);
  });

  it.each([
    ['the server offers no roles', supervisor, []],
    ['the visitor is on an account that is not one of the roles', visitor(null, []), demoRoles],
  ])('has the words alone when %s', (_, user, roles) => {
    show(user, roles);
    expect(screen.getByRole('status')).toHaveTextContent('You are using the public demo as a visitor');
    expect(screen.queryByRole('button', { name: 'Switch role' })).toBeNull();
  });
});

describe('switching role', () => {
  it('offers the three roles with the one held chosen, and nothing to do until another is', async () => {
    const { baseElement } = show();
    const { user, dialog } = await openSwitch();
    expect(dialog.getAllByRole('radio').map((r) => (r as HTMLInputElement).value)).toEqual([
      'supervisor',
      'patrol',
      'records',
    ]);
    expect(dialog.getByRole('radio', { name: 'Supervisor (now)' })).toBeChecked();
    expect(dialog.getByRole('radio', { name: 'Records clerk' })).toHaveAccessibleDescription('Answers requests.');
    expect(dialog.getByRole('button', { name: 'Switch role' })).toBeDisabled();
    expect((await axe(baseElement)).violations).toEqual([]);

    await user.click(dialog.getByRole('radio', { name: 'Records clerk' }));
    expect(dialog.getByRole('button', { name: 'Switch role' })).toBeEnabled();
    expect(order).toEqual([]);
  });

  it('sends the role, tells the other tabs, clears the cache and loads this page, in that order', async () => {
    show();
    const { user, dialog } = await openSwitch();
    await user.click(dialog.getByRole('radio', { name: 'Records clerk' }));
    await user.click(dialog.getByRole('button', { name: 'Switch role' }));

    await waitFor(() => expect(order).toEqual(['request', 'broadcast', 'clear', 'load']));
    expect(asked).toEqual([{ role: 'records' }]);
    expect(sessionEvents.announceChangedUser).toHaveBeenCalledWith(clerk.userId);
    expect(page.load).toHaveBeenCalledWith('/app/names?status=open');
    // Should the load be stopped, nothing of the last role's page is left to use.
    expect(document.documentElement).not.toBeVisible();
  });

  it('changes nothing when cancelled', async () => {
    show();
    const { user, dialog } = await openSwitch();
    await user.click(dialog.getByRole('radio', { name: 'Records clerk' }));
    await user.click(dialog.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(order).toEqual([]);
  });

  it('says why the server refused, and changes nothing: no broadcast, no cache cleared, no load', async () => {
    answer = () =>
      json(429, { code: 'demo-limit', status: 429, title: 'Demo limit', detail: 'The demo is full this hour.' });
    show();
    const { user, dialog } = await openSwitch();
    await user.click(dialog.getByRole('radio', { name: 'Patrol officer' }));
    await user.click(dialog.getByRole('button', { name: 'Switch role' }));

    expect(await dialog.findByText(/The demo is full this hour/)).toBeInTheDocument();
    expect(order).toEqual(['request']);
    expect(dialog.getByRole('button', { name: 'Switch role' })).toBeEnabled();
  });

  it('is disabled, with the reason beside it, while this tab edits under a record lock', () => {
    show();
    act(() => {
      done = lockEvents.holdWhileEditing('/api/v1/incidents/1', async () => undefined);
    });
    expect(switchButton()).toBeDisabled();
    expect(switchButton()).toHaveAccessibleDescription('Save or release the record you are editing to switch role.');
    act(() => done());
    expect(switchButton()).toBeEnabled();
  });

  it('is disabled while a form on the page holds typed input, or something shown only once is on screen', () => {
    show();
    const typing = renderHook(({ unsaved }) => useReportUnsaved(unsaved), { initialProps: { unsaved: true } });
    expect(switchButton()).toBeDisabled();
    expect(switchButton()).toHaveAccessibleDescription('Finish what you are working on here to switch role.');
    typing.rerender({ unsaved: false });
    expect(switchButton()).toBeEnabled();

    const shown = render(<TemporaryPassword password="Harbor-Lantern-Quiet-42" forName="Dana Reyes" />);
    expect(switchButton()).toBeDisabled();
    shown.unmount();
    expect(switchButton()).toBeEnabled();
  });

  it('sends nothing when editing began behind the open dialog', async () => {
    show();
    const { user, dialog } = await openSwitch();
    await user.click(dialog.getByRole('radio', { name: 'Records clerk' }));
    act(() => {
      done = lockEvents.holdWhileEditing('/api/v1/incidents/1', async () => undefined);
    });
    await user.click(dialog.getByRole('button', { name: 'Switch role' }));
    expect(await dialog.findByText(/Save or discard what you are working on/)).toBeInTheDocument();
    expect(order).toEqual([]);
  });
});

describe('the page after a change of role', () => {
  const to = (pathname: string, next: CurrentUser) =>
    pageAfterRoleChange(supervisor, next, { pathname, search: {} }, `/app${pathname}?tab=people`);

  it('is the same page when the other role has its entry too', () => {
    expect(to('/names/1b2c', clerk)).toBe('/app/names/1b2c?tab=people');
  });

  it("is the role's starting screen when the other role's menu lacks the entry, and from Home", () => {
    expect(to('/names/duplicates', clerk)).toBe('/app/start');
    expect(to('/', clerk)).toBe('/app/start');
  });

  it("is the role's starting screen from a page no menu entry leads to", () => {
    expect(to('/no-such-page', clerk)).toBe('/app/start');
  });
});
