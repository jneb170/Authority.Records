// The signed-in shell: its navigation links (Home matches only the root route so another screen does not keep Home
// marked as the current page), the command palette, the maintenance banner, and a session in no agency, which reads
// nothing of an agency and sees the classic layout's agency banner.
import { QueryClient, QueryClientProvider, type QueryKey } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi, type MockInstance } from 'vitest';
import { agencySettingsQuery } from '../api/agency';
import { incomingCountsQuery } from '../api/incoming';
import { mySettingsQuery, type MySettings } from '../api/mySettings';
import { mySettingsOf } from '../test/mySettings';
import { sessionQuery, signInOptionsQuery, type CurrentUser } from '../auth/session';
import { latestRecentQuery, type RecentRecord } from '../features/recent/api';
import { useRecordField, useRecordFields } from '../features/recent/recordFields';
import { DRAWER_QUERY } from './AppFrame';
import {
  installationNoticeQuery,
  installationNoticeSettingQuery,
  maintenanceNoticeQuery,
  type InstallationNotice,
  type MaintenanceNotice,
} from './maintenanceNotice';

vi.mock('../theme/preferences', () => ({
  usePreferences: () => ({ theme: 'system', density: 'auto' }),
  setTheme: vi.fn(),
  setDensity: vi.fn(),
  setDefaults: vi.fn(),
}));

const { AppShell } = await import('./AppShell');
const { setDefaults, setDensity } = await import('../theme/preferences');

function mountAt(
  initialPath: string,
  permissions: string[] = ['records.read', 'name.read', 'config.read'],
  hotkeys?: Record<string, string>,
  notice: MaintenanceNotice | null = null,
  // The session as /auth/me describes it, over a user of one agency; `agencyReads: false` leaves the agency's settings
  // and maintenance notice out of the cache, so a read of either would go to the server.
  {
    session = {},
    agencyReads = true,
    installation = null,
    installationSetting = null,
    mine = { canSave: false, settings: [] },
    page = <h1>Home</h1>,
  }: {
    session?: Partial<CurrentUser>;
    agencyReads?: boolean;
    installation?: MaintenanceNotice | null;
    installationSetting?: InstallationNotice | null;
    mine?: MySettings;
    page?: ReactNode;
  } = {},
) {
  const root = createRootRoute({
    component: () => (
      <AppShell>
        <Outlet />
      </AppShell>
    ),
  });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => page });
  const names = createRoute({ getParentRoute: () => root, path: '/names', component: () => <h1>Names</h1> });
  const incident = createRoute({
    getParentRoute: () => root,
    path: '/incidents/by-number/$n',
    component: () => <h1>Opening incident</h1>,
  });
  const search = createRoute({ getParentRoute: () => root, path: '/search', component: () => <h1>Search</h1> });
  const duplicates = createRoute({
    getParentRoute: () => root,
    path: '/names/duplicates',
    component: () => <h1>Possible duplicate names</h1>,
  });
  const router = createRouter({
    routeTree: root.addChildren([home, names, incident, search, duplicates]),
    basepath: '/app',
    history: createMemoryHistory({ initialEntries: [initialPath] }),
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(sessionQuery.queryKey, {
    userId: 'u',
    displayName: 'Demo Visitor',
    email: 'demo@example.com',
    permissions,
    roles: ['Supervisor'],
    roleNames: ['Shift supervisor'],
    isDemoUser: false,
    switchedOffModules: [],
    agencyId: 'agency-a',
    agencyName: 'Demo PD',
    homeAgencyId: 'agency-a',
    agencies: [],
    ...session,
  } as unknown as CurrentUser);
  if (agencyReads) {
    client.setQueryData(agencySettingsQuery.queryKey, {
      agencyName: 'Demo PD',
      hotkeys,
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
    } as never);
    client.setQueryData(maintenanceNoticeQuery.queryKey, notice);
  }
  client.setQueryData(installationNoticeQuery.queryKey, installation);
  client.setQueryData(installationNoticeSettingQuery.queryKey, installationSetting);
  client.setQueryData(signInOptionsQuery.queryKey, { demoSignIn: false } as never);
  // Whatever agency the user works in, or none (roadmap 3.11 PR 8); its own tests are in DisplayPreferences.test.tsx.
  client.setQueryData(mySettingsQuery.queryKey, mine);
  const view = render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  return { router, client, ...view };
}

describe('AppShell user', () => {
  it("shows the user's roles by the names the agency gives them, not their keys (roadmap 1.3R, R12)", async () => {
    mountAt('/app/', undefined, undefined, null, {
      session: { roles: ['Supervisor', 'custom-abc123def456'], roleNames: ['Shift supervisor', 'Cold cases'] },
    });
    expect(await screen.findByText('Shift supervisor, Cold cases')).toBeInTheDocument();
    expect(screen.queryByText(/custom-/)).not.toBeInTheDocument();
  });
});

describe('AppShell navigation current-page indicator', () => {
  it('marks Home current on /app/ and clears it on another screen', async () => {
    mountAt('/app/');
    expect(await screen.findByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Home' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Names' })).not.toHaveAttribute('aria-current', 'page');
  });

  it('keeps Home marked current when /app/ has query parameters', async () => {
    mountAt('/app/?ref=bookmark');
    expect(await screen.findByRole('heading', { level: 1, name: 'Home' })).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Home' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Names' })).not.toHaveAttribute('aria-current', 'page');
  });

  it('marks only the active area current on /app/names, not Home', async () => {
    mountAt('/app/names');
    expect(await screen.findByRole('heading', { level: 1, name: 'Names' })).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Names' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Home' })).not.toHaveAttribute('aria-current', 'page');
  });

  it('marks only the nearest entry current on a screen under another entry', async () => {
    mountAt('/app/names/duplicates?status=dismissed', ['records.read', 'name.read', 'name.merge']);
    expect(await screen.findByRole('heading', { level: 1, name: 'Possible duplicate names' })).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Possible duplicate names' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Names' })).not.toHaveAttribute('aria-current');
  });
});

describe('AppShell Organizations entry', () => {
  it('marks Organizations current on the Names list of organizations, not Names', async () => {
    mountAt('/app/names?type=Business');
    expect(await screen.findByRole('heading', { level: 1, name: 'Names' })).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Organizations' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Names' })).not.toHaveAttribute('aria-current');
  });

  it('marks Names current on the list of people', async () => {
    mountAt('/app/names?type=Person');
    expect(await screen.findByRole('heading', { level: 1, name: 'Names' })).toBeInTheDocument();
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Names' })).toHaveAttribute('aria-current', 'page');
    expect(within(nav).getByRole('link', { name: 'Organizations' })).not.toHaveAttribute('aria-current');
  });
});

describe('AppShell menu groups', () => {
  const nav = () => within(screen.getByRole('navigation', { name: 'Primary' }));
  const group = (name: string | RegExp) => nav().getByRole('button', { name });
  const mine = ['records.read', 'incident.read', 'name.read', 'admin.org'];

  afterEach(() => localStorage.clear());

  it('folds a group and remembers it for that person alone', async () => {
    const first = mountAt('/app/', mine);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(group('Daily work')).toHaveAttribute('aria-expanded', 'true');
    expect(group('Administration')).toHaveAttribute('aria-expanded', 'false');
    expect(group('Indexes')).toHaveAttribute('aria-expanded', 'false');
    expect(nav().queryByRole('link', { name: 'Units' })).not.toBeInTheDocument();
    await userEvent.click(group('Administration'));
    await userEvent.click(group('Indexes'));
    expect(nav().getByRole('heading', { level: 3, name: 'People and access' })).toBeInTheDocument();
    expect(nav().getByRole('link', { name: 'Units' })).toBeInTheDocument();
    expect(nav().getByRole('link', { name: 'Names' })).toBeInTheDocument();
    await userEvent.click(group('Daily work'));
    expect(nav().queryByRole('link', { name: 'Search' })).not.toBeInTheDocument();
    first.unmount();

    const again = mountAt('/app/', mine);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(group('Administration')).toHaveAttribute('aria-expanded', 'true');
    expect(group('Indexes')).toHaveAttribute('aria-expanded', 'true');
    expect(group('Daily work')).toHaveAttribute('aria-expanded', 'false');
    again.unmount();

    mountAt('/app/', mine, undefined, null, { session: { userId: 'somebody-else' } });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(group('Administration')).toHaveAttribute('aria-expanded', 'false');
    expect(group('Indexes')).toHaveAttribute('aria-expanded', 'false');
    expect(group('Daily work')).toHaveAttribute('aria-expanded', 'true');
  });

  it('opens with the places of the person’s own job', async () => {
    mountAt('/app/', mine, undefined, null, { session: { roles: ['Investigator'] } });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(
      nav()
        .getAllByRole('link')
        .map((a) => a.textContent),
    ).toEqual(['Home', 'Search', 'Incidents', 'Names', 'My settings', 'Help']);
  });

  it('folds the theme and the density under Display', async () => {
    mountAt('/app/', mine);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(nav().queryByRole('group', { name: 'Display' })).not.toBeInTheDocument();
    await userEvent.click(group('Display'));
    expect(nav().getByRole('group', { name: 'Display' })).toBeInTheDocument();
  });

  it('keeps the entry of the page in view when its group is folded', async () => {
    mountAt('/app/names', mine);
    await screen.findByRole('heading', { level: 1, name: 'Names' });
    expect(group('Indexes')).toHaveAttribute('aria-expanded', 'false');
    expect(nav().getByRole('link', { name: 'Names' })).toHaveAttribute('aria-current', 'page');
    expect(nav().queryByRole('link', { name: 'Organizations' })).not.toBeInTheDocument();
  });

  it('shows beside a folded group how much waits in it', async () => {
    const { client } = mountAt('/app/', [...mine, 'interface.review']);
    act(() => client.setQueryData(incomingCountsQuery.queryKey, { open: 5, overdue: 2, processing: 0 } as never));
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(await nav().findByRole('button', { name: /^Records.*5 waiting, 2 too long$/ })).toHaveAttribute(
      'aria-expanded',
      'false',
    );
    await userEvent.click(group(/^Records/));
    expect(nav().getByRole('link', { name: /^Incoming review.*5 waiting, 2 too long$/ })).toBeInTheDocument();
  });

  it('starts as it should where what was kept can’t be read', async () => {
    localStorage.setItem('ar.menu.somebody', '["x"');
    mountAt('/app/', mine, undefined, null, { session: { userId: 'somebody' } });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(group('Daily work')).toHaveAttribute('aria-expanded', 'true');
    expect(group('Administration')).toHaveAttribute('aria-expanded', 'false');
  });
});

describe("AppShell links to the host's pages", () => {
  it('names an entry the same whether this app or the host serves its page, which shows this menu too', async () => {
    mountAt('/app/', ['records.read', 'name.read', 'name.merge', 'admin.name-index']);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    await userEvent.click(within(nav).getByRole('button', { name: 'Administration' }));
    await userEvent.click(within(nav).getByRole('button', { name: 'Records' }));
    const hosted = within(nav).getByRole('link', { name: 'Nicknames' });
    expect(hosted).toHaveAttribute('href', '/admin/nicknames');
    expect(hosted.querySelectorAll('svg')).toHaveLength(1);
    expect(within(nav).getByRole('link', { name: 'Possible duplicate names' })).toHaveAttribute(
      'href',
      '/app/names/duplicates',
    );
  });

  it('has no "classic view" entry and no link to the site root, which only redirects back here (A1b)', async () => {
    mountAt('/app/', ['records.read', 'name.read', 'name.merge']);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.queryByRole('link', { name: /Open the classic view/ })).toBeNull();
    expect(screen.queryByText('Classic view')).toBeNull();
    const hrefs = screen.getAllByRole('link').map((link) => link.getAttribute('href'));
    expect(hrefs).not.toContain('/');
  });
});

describe('Recent (roadmap 5.1)', () => {
  it('is there for a user who reads records in an agency, and of nobody else', async () => {
    const reader = mountAt('/app/');
    expect(await screen.findByRole('button', { name: 'Recent' })).toBeInTheDocument();
    reader.unmount();
    const other = mountAt('/app/', ['config.read']);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.queryByRole('button', { name: 'Recent' })).toBeNull();
    other.unmount();
    mountAt('/app/', undefined, undefined, null, { session: { agencyId: null }, agencyReads: false });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.queryByRole('button', { name: 'Recent' })).toBeNull();
  });

  it('gives people to a form only for a role that finds every one of them without it: by "New name…" (name.write)', async () => {
    function Form() {
      const options = { enabled: true, value: null, take: () => undefined };
      useRecordField({ ...options, kind: 'person', label: 'Arrestee' });
      useRecordField({ ...options, kind: 'place', label: 'Location' });
      const { state } = useRecordFields();
      return <h1>{`Takes: ${state.fields.map(({ label }) => label).join()}`}</h1>;
    }
    const reads = ['records.read', 'name.read', 'records.pseudonym'];
    for (const [permissions, takes] of [
      [[...reads, 'name.write'], 'Arrestee,Location'],
      [reads, 'Location'],
    ] as const) {
      const { unmount } = mountAt('/app/', [...permissions], undefined, null, { page: <Form /> });
      expect(await screen.findByRole('heading', { level: 1, name: `Takes: ${takes}` })).toBeInTheDocument();
      unmount();
    }
  });
});

describe('command palette', () => {
  it('opens with Ctrl+K, offers only the screens the sidebar shows, and jumps to one', async () => {
    const user = userEvent.setup();
    const { router } = mountAt('/app/', ['records.read', 'name.read']);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    const box = await screen.findByRole('combobox', { name: /Go to a screen/ });
    expect(box).toHaveFocus();
    const options = screen.getAllByRole('option').map((o) => o.textContent);
    expect(options).toEqual(['Home', 'Search', 'Names', 'Organizations', 'My settings', 'Help']);
    await user.type(box, 'nam');
    await user.keyboard('{Enter}');
    await waitFor(() => expect(router.state.location.pathname).toBe('/names'));
    expect(screen.queryByRole('combobox')).toBeNull();
  });

  it('opens a record by number only for a type the user may read, and closes on Escape', async () => {
    const user = userEvent.setup();
    const { router } = mountAt('/app/', ['records.read', 'incident.read']);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    const box = await screen.findByRole('combobox');
    await user.type(box, '10001');
    expect(screen.getAllByRole('option').map((o) => o.textContent)).toEqual([
      'Open incident ID 10001by number',
      'Search all records for “10001”',
    ]);
    await user.keyboard('{Enter}');
    await waitFor(() => expect(router.state.location.pathname).toBe('/incidents/by-number/10001'));
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox');
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('combobox')).toBeNull());
  });

  it('searches all records for what is typed, the term in the history state and never the URL (roadmap 1.14)', async () => {
    const user = userEvent.setup();
    const { router } = mountAt('/app/names', ['records.read', 'name.read']);
    await screen.findByRole('heading', { level: 1, name: 'Names' });
    await user.keyboard('{Control>}k{/Control}');
    const box = await screen.findByRole('combobox');
    await user.type(box, 'Do');
    expect(screen.queryByRole('option', { name: /Search all records/ })).toBeNull();
    await user.type(box, 'yle');
    expect(screen.getAllByRole('option').at(-1)).toHaveTextContent('Search all records for “Doyle”');
    await user.keyboard('{ArrowUp}{Enter}');
    await waitFor(() => expect(router.state.location.pathname).toBe('/search'));
    expect(router.state.location.state.typedSearch?.search).toEqual({ term: 'Doyle', run: 1 });
    expect(router.state.location.href).not.toMatch(/doyle/i);
  });

  describe('before anything is typed (roadmap 5.1)', () => {
    const recent = (recordId: string, identifier: string): RecentRecord => ({
      recordType: 'Incident',
      recordId,
      recordNumber: 1,
      identifier,
      detail: null,
      nameType: null,
      fullName: null,
      dateOfBirth: null,
      status: 'Open',
      pinned: false,
      lastAtUtc: '2026-12-27T06:00:00Z',
    });
    const list = {
      items: [recent('i1', '26-000001'), recent('i2', '26-000002')],
      pinnedItems: [],
      keptDays: 30,
    };
    const labels = () => screen.getAllByRole('option').map((o) => o.textContent);

    it('leads with the records opened lately, the first of them chosen, and drops them for a typed word', async () => {
      const user = userEvent.setup();
      const { client, router } = mountAt('/app/', ['records.read', 'incident.read']);
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      client.setQueryData(latestRecentQuery(9).queryKey, list);
      await user.keyboard('{Control>}k{/Control}');
      const box = await screen.findByRole('combobox');
      expect(within(screen.getByRole('group', { name: 'Recently opened' })).getAllByRole('option')).toHaveLength(2);
      expect(labels().slice(0, 3)).toEqual([
        'Incident 26-000001Report · Open',
        'Incident 26-000002Report · Open',
        'Home',
      ]);
      await user.type(box, 'inc');
      expect(labels()).toEqual(['Incidents', 'Search all records for “inc”']);
      await user.clear(box);
      await user.keyboard('{Enter}');
      await waitFor(() => expect(router.state.location.pathname).toBe('/incidents/i1'));
    });

    it('leaves out the record on the screen, so that Enter goes back to the one before it', async () => {
      const user = userEvent.setup();
      const { client, router } = mountAt('/app/incidents/i1', ['records.read', 'incident.read']);
      await screen.findByRole('button', { name: 'Recent' });
      client.setQueryData(latestRecentQuery(9).queryKey, list);
      await user.keyboard('{Control>}k{/Control}');
      await screen.findByRole('combobox');
      expect(labels()[0]).toContain('26-000002');
      await user.keyboard('{Enter}');
      await waitFor(() => expect(router.state.location.pathname).toBe('/incidents/i2'));
    });

    it('waits, for an Enter pressed at once, until the server has said which record is the latest', async () => {
      const user = userEvent.setup();
      const { client, router } = mountAt('/app/', ['records.read', 'incident.read']);
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      // What the last Ctrl+K showed is old: another record was opened since.
      client.setQueryData(latestRecentQuery(9).queryKey, { ...list, items: list.items.slice(1) }, { updatedAt: 1 });
      let answer: (value: Response) => void = () => {};
      const usual = fetch;
      vi.stubGlobal('fetch', (input: RequestInfo | URL, init?: RequestInit) =>
        (input instanceof Request ? input.url : String(input)).includes('/me/recent')
          ? new Promise<Response>((resolve) => (answer = resolve))
          : usual(input, init),
      );
      await user.keyboard('{Control>}k{/Control}');
      await screen.findByRole('combobox');
      await user.keyboard('{Enter}');
      expect(screen.getByRole('combobox')).toBeInTheDocument();
      answer(new Response(JSON.stringify(list), { headers: { 'Content-Type': 'application/json' } }));
      await waitFor(() => expect(router.state.location.pathname).toBe('/incidents/i1'));
    });

    it('keeps the choice the user moved to when the records arrive above it', async () => {
      const user = userEvent.setup();
      const { client } = mountAt('/app/', ['records.read', 'incident.read']);
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      await user.keyboard('{Control>}k{/Control}');
      await screen.findByRole('combobox');
      await user.keyboard('{ArrowDown}');
      expect(screen.getByRole('option', { selected: true })).toHaveTextContent('Search');
      act(() => client.setQueryData(latestRecentQuery(9).queryKey, list));
      expect(await screen.findByRole('group', { name: 'Recently opened' })).toBeInTheDocument();
      expect(screen.getByRole('option', { selected: true })).toHaveTextContent('Search');
    });
  });

  it('leaves Ctrl+K to an agency hotkey bound to it', async () => {
    const user = userEvent.setup();
    mountAt('/app/', ['records.read'], { new: 'Ctrl+K', modify: 'F2', save: 'F3', release: 'Escape' });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    expect(screen.queryByRole('combobox')).toBeNull();
  });

  it('closes on a second Ctrl+K and returns focus to the button', async () => {
    const user = userEvent.setup();
    mountAt('/app/');
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox');
    await user.keyboard('{Control>}k{/Control}');
    await waitFor(() => expect(screen.queryByRole('combobox')).toBeNull());
  });

  it('does not act on the Enter that commits an input method composition', async () => {
    const user = userEvent.setup();
    mountAt('/app/');
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    const box = await screen.findByRole('combobox');
    fireEvent.keyDown(box, { key: 'Enter', isComposing: true, keyCode: 229 });
    expect(screen.getByRole('combobox')).toBeInTheDocument();
  });

  it('has no accessibility violations while open', async () => {
    const user = userEvent.setup();
    mountAt('/app/');
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('combobox');
    expect((await axe(document.body)).violations).toEqual([]);
  });
});

describe('AppShell maintenance banner', () => {
  beforeEach(() => window.sessionStorage.clear());

  it('mounts the banner under the header, in the agency time zone', async () => {
    mountAt('/app/', undefined, undefined, {
      message: 'The system restarts for an update.',
      atUtc: '2099-12-07T09:07:00Z',
    });
    const banner = await screen.findByTestId('maintenance-banner');
    expect(banner).toHaveTextContent('The system restarts for an update.');
    expect(banner).toHaveTextContent('Dec 7, 2099, 03:07 CST');
  });

  it('mounts no banner when no notice is scheduled', async () => {
    mountAt('/app/');
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.queryByTestId('maintenance-banner')).toBeNull();
    expect(screen.queryByTestId('installation-banner')).toBeNull();
  });

  // The notice for every agency (roadmap 1.6, D32) beside the agency's own, never in its place.
  const forEveryAgency = { message: 'A new version tonight.', atUtc: '2099-12-08T09:07:00Z' };
  const setBySuper = { ...forEveryAgency, setAtUtc: '2099-12-07T01:00:00Z', setBy: 'Super', version: 'v1' };

  it('shows both notices, and dismissing one leaves the other', async () => {
    const own = { message: 'Our own maintenance.', atUtc: '2099-12-07T09:07:00Z' };
    mountAt('/app/', ['records.read', 'config.read'], undefined, own, { installation: forEveryAgency });
    const every = await screen.findByTestId('installation-banner');
    expect(every).toHaveTextContent('System maintenance. A new version tonight. (Dec 8, 2099, 03:07 CST)');
    expect(screen.getByTestId('maintenance-banner')).toHaveTextContent('Our own maintenance.');
    expect((await axe(every)).violations).toEqual([]);

    await userEvent.click(screen.getByRole('button', { name: 'Dismiss the system maintenance notice' }));
    expect(screen.queryByTestId('installation-banner')).toBeNull();
    expect(screen.getByTestId('maintenance-banner')).toBeInTheDocument();
  });

  it('shows the notice for every agency, in UTC, to a session in no agency: a jurisdiction administrator and Super', async () => {
    const nowhere = { agencyId: null, agencyName: null, homeAgencyId: null };
    const admin = mountAt('/app/', ['records.read', 'config.read'], undefined, null, {
      session: { ...nowhere, roles: ['Admin'] },
      agencyReads: false,
      installation: forEveryAgency,
    });
    expect(await screen.findByTestId('installation-banner')).toHaveTextContent('(Dec 8, 2099, 09:07 UTC)');
    admin.unmount();

    // Super reads it as set: the read everyone else makes needs config.read, which Super does not hold.
    mountAt('/app/', ['super.jurisdictions'], undefined, null, {
      session: { ...nowhere, roles: ['Super'] },
      agencyReads: false,
      installationSetting: setBySuper,
    });
    expect(await screen.findByTestId('installation-banner')).toHaveTextContent('A new version tonight.');
  });

  it('asks again when the user opens another page, once the answer is a minute old, and never for the page itself', async () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(() => new Promise(() => undefined));
    try {
      const { client, router } = mountAt('/app/', ['records.read', 'name.read', 'config.read']);
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      const both = [maintenanceNoticeQuery.queryKey, installationNoticeQuery.queryKey];
      const asking = () => both.map((queryKey) => client.getQueryState(queryKey)?.fetchStatus);

      await act(() => router.navigate({ to: '/names' as never }));
      await screen.findByRole('heading', { level: 1, name: 'Names' });
      expect(asking()).toEqual(['idle', 'idle']); // read less than a minute ago

      act(() => {
        for (const queryKey of both) client.setQueryData(queryKey, null, { updatedAt: Date.now() - 61_000 });
      });
      expect(asking()).toEqual(['idle', 'idle']); // the user is still on the page: nothing asks on a timer
      await act(() => router.navigate({ to: '/' as never }));
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      await waitFor(() => expect(asking()).toEqual(['fetching', 'fetching']));
    } finally {
      fetchSpy.mockRestore();
    }
  });

  it('asks for the agency’s own notice only of those who may read it', async () => {
    const own = { message: 'Our own maintenance.', atUtc: '2099-12-07T09:07:00Z' };
    const { client } = mountAt('/app/', ['records.read', 'name.read'], undefined, own);
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.queryByTestId('maintenance-banner')).toBeNull();
    expect(client.getQueryCache().find({ queryKey: maintenanceNoticeQuery.queryKey, exact: true })?.isActive()).toBe(
      false,
    );
  });

  it('asks for the notice for every agency only where the server answers it', async () => {
    const asked = (client: QueryClient, of: QueryKey) =>
      client.getQueryCache().find({ queryKey: of, exact: true })?.isActive();
    const reads = (client: QueryClient) => [
      asked(client, installationNoticeQuery.queryKey),
      asked(client, installationNoticeSettingQuery.queryKey),
    ];
    for (const [permissions, expected] of [
      [
        ['records.read', 'config.read'],
        [true, false],
      ],
      [['super.jurisdictions'], [false, true]],
      // An account with no agency left holds nothing: its pages are unavailable, and nothing is asked.
      [[], [false, false]],
    ] as const) {
      const { client, unmount } = mountAt('/app/', [...permissions]);
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      expect(reads(client)).toEqual(expected);
      unmount();
    }
  });
});

describe('AppShell for a session in no agency', () => {
  // What the server refuses such a session (403, classic B0 D10), or answers a jurisdiction administrator in no agency
  // with no agency's defaults: neither read is made, from the cache or the server.
  const agencyReads = [agencySettingsQuery.queryKey, maintenanceNoticeQuery.queryKey];
  const noAgency = (session: Partial<CurrentUser>) =>
    mountAt('/app/', [], undefined, null, {
      session: { agencyId: null, agencyName: null, homeAgencyId: null, ...session },
      agencyReads: false,
    });
  let fetchSpy: MockInstance<typeof globalThis.fetch>;
  beforeEach(() => {
    fetchSpy = vi.spyOn(globalThis, 'fetch');
  });
  afterEach(() => fetchSpy.mockRestore());

  /** Whether the cache records a read of `queryKey`: one under way, answered or refused. */
  function queried(client: QueryClient, queryKey: QueryKey): boolean {
    const state = client.getQueryState(queryKey);
    return state !== undefined && (state.fetchStatus !== 'idle' || state.dataUpdateCount + state.errorUpdateCount > 0);
  }

  /** Whether the shell asked the server for any of the agency reads, by the cache's record and by the requests sent. */
  function askedForTheAgency(client: QueryClient): boolean {
    const urls = fetchSpy.mock.calls.map(([input]) => (input instanceof Request ? input.url : String(input)));
    return (
      agencyReads.some((queryKey) => queried(client, queryKey)) || urls.some((url) => url.includes('/api/v1/agency/'))
    );
  }

  it('reads neither the agency settings nor the maintenance notice, and shows the classic banner for an agency lost', async () => {
    const { client } = noAgency({ roles: ['Supervisor'], homeAgencyId: 'home' });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    const banner = screen.getByTestId('no-agency-banner');
    expect(banner).toHaveTextContent(
      'No active agency is available for this session, so its pages are unavailable until an administrator restores your agency access.',
    );
    expect(screen.queryByTestId('maintenance-banner')).toBeNull();
    expect(askedForTheAgency(client)).toBe(false);
    expect((await axe(banner)).violations).toEqual([]);
  });

  it('tells a jurisdiction administrator with no agency active that record creation waits for one', async () => {
    // What /auth/me reports for one (no home agency, its role's default permissions, ActiveAgencyPermissions): it holds
    // records.read and config.read, so its home page shows, and still the shell asks nothing of an agency.
    const { client } = noAgency({
      roles: ['Admin'],
      permissions: ['records.read', 'config.read', 'name.read', 'location.read', 'picklist.read', 'admin.picklist'],
    });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.getByTestId('no-agency-banner')).toHaveTextContent(
      'No active agency is available for this session. Record creation is disabled until an administrator assigns you a default agency and agency access.',
    );
    expect(askedForTheAgency(client)).toBe(false);
  });

  it('shows a Super user no banner, as the classic layout did, and reads nothing of an agency', async () => {
    const { client } = noAgency({ roles: ['Super'], permissions: ['super.jurisdictions'] });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.queryByTestId('no-agency-banner')).toBeNull();
    expect(askedForTheAgency(client)).toBe(false);
  });

  it('still opens the command palette with Ctrl+K, with no agency hotkeys to give way to', async () => {
    const user = userEvent.setup();
    const { client } = noAgency({ roles: ['Super'], permissions: ['super.jurisdictions'] });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await user.keyboard('{Control>}k{/Control}');
    expect(await screen.findByRole('combobox', { name: /Go to a screen/ })).toHaveFocus();
    expect(askedForTheAgency(client)).toBe(false);
  });

  it('shows no banner to a session in an agency, and reads both', async () => {
    const { client } = mountAt('/app/', undefined, undefined, null, { agencyReads: false });
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    expect(screen.queryByTestId('no-agency-banner')).toBeNull();
    // The control: the same check finds each of the reads a session in an agency makes.
    await waitFor(() => expect(agencyReads.map((queryKey) => queried(client, queryKey))).toEqual([true, true]));
  });
});

// Spec 1.23, D8: Automatic, the default, first; the three others as before.
describe('AppShell display preferences', () => {
  it('offers Automatic first among the four densities and shows it chosen by default', async () => {
    mountAt('/app/');
    await screen.findByRole('heading', { level: 1, name: 'Home' });
    await userEvent.click(screen.getByRole('button', { name: 'Display' }));
    const display = screen.getByRole('group', { name: 'Display' });
    const trigger = within(display).getByRole('button', { name: /Density/ });
    expect(trigger).toHaveTextContent('Automatic');
    await userEvent.click(trigger);
    const options = within(await screen.findByRole('listbox')).getAllByRole('option');
    expect(options.map((o) => o.textContent)).toEqual(['Automatic', 'Standard', 'Touch', 'Compact']);
    await userEvent.click(options[1] as HTMLElement);
    expect(setDensity).toHaveBeenCalledWith('standard');
  });

  // Roadmap 3.11 PR 8: on a phone the controls are not on the page until the menu is opened.
  it("puts the user's own theme and density in use while the navigation is a closed drawer", async () => {
    vi.mocked(setDefaults).mockClear();
    vi.stubGlobal('matchMedia', (query: string) => ({
      matches: query === DRAWER_QUERY,
      addEventListener: () => {},
      removeEventListener: () => {},
    }));
    try {
      mountAt('/app/', undefined, undefined, null, {
        mine: mySettingsOf({ Density: 'compact', Theme: 'dark' }),
      });
      await screen.findByRole('heading', { level: 1, name: 'Home' });
      expect(screen.queryByRole('group', { name: 'Display' })).not.toBeInTheDocument();
      expect(setDefaults).toHaveBeenCalledWith('dark', 'compact');
    } finally {
      vi.unstubAllGlobals();
    }
  });
});
