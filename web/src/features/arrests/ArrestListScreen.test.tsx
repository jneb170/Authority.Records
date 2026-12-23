// The arrest list's filters with the router and the API replaced: what the typing pause asks the history entry for,
// that the suspect's name is never in the URL, and that an identifier is never sent.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { ArrestListParams } from './api';

type Nav = {
  search: (prev: object) => Record<string, unknown>;
  state?: (prev: object) => { typedSearch?: Record<string, { q?: string } | undefined> };
  replace?: boolean;
};
const navigate = vi.fn<(nav: Nav) => void>();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
  useMatch: () => undefined,
  useRouterState: ({ select }: { select: (s: { status: string; location: { state: object } }) => unknown }) =>
    select({ status: 'idle', location: { state: routerState } }),
}));
let routerState: object = {};
const restored: string[] = [];
let restoreAnswer: unknown;
vi.mock('./lifecycle', async (original) => ({
  ...(await original<typeof import('./lifecycle')>()),
  restoreArrest: (id: string) => {
    restored.push(id);
    return restoreAnswer instanceof Error ? Promise.reject(restoreAnswer) : Promise.resolve();
  },
}));
/** Whether the agency says how soon an arrest is reported to the state. */
let arrestNumberAsked = false;
/** Whether the agency has a limit to see a magistrate, and any custody limit at all. */
let arrestMagistrateLimitSet = false;
let arrestLimitsSet = false;
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      lockTimeoutSeconds: 600,
      arrestNumberAsked,
      arrestMagistrateLimitSet,
      arrestLimitsSet,
      hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
    },
    error: null,
  }),
}));
let permissions = ['arrest.read'];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  arrestListQuery: (params: ArrestListParams) => ({
    queryKey: ['arrests', 'list', params],
    queryFn: () => Promise.resolve({ items: [], pageNumber: 1, pageSize: 50, totalCount: 0 }),
  }),
}));

let asksOfStops = false;
vi.mock('../field-contacts/StopQuestion', () => ({ useAsksOfStops: () => asksOfStops }));

const { ArrestListScreen } = await import('./ArrestListScreen');

const params: ArrestListParams = { sort: 'num', desc: true, page: 1, size: 50 };

function mount(p: ArrestListParams = params) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ArrestListScreen params={p} />
    </QueryClientProvider>,
  );
}

/** The suspect text each navigate call kept in the history entry, its URL, and whether it replaced the entry. */
const asked = () =>
  navigate.mock.calls.map(([nav]) => ({
    q: nav.state?.({}).typedSearch?.arrests?.q,
    url: nav.search({}),
    replace: nav.replace,
  }));

describe('the arrest list export', () => {
  beforeEach(() => {
    permissions = ['arrest.read'];
  });
  it('offers the CSV export only with records.export and arrest.read', async () => {
    permissions = ['arrest.read'];
    const { unmount } = mount();
    await screen.findByRole('heading', { name: 'Arrests' });
    expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();
    unmount();
    permissions = ['records.export'];
    const second = mount();
    await screen.findByRole('heading', { name: 'Arrests' });
    expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();
    second.unmount();
    permissions = ['arrest.read', 'records.export'];
    mount();
    expect(await screen.findByRole('button', { name: 'Export to CSV' })).toBeInTheDocument();
  });
});

describe('the arrest list filters', () => {
  beforeEach(() => navigate.mockClear());

  it('offers "Stop data missing" only where the state asks for a stop’s data, also from a saved address', async () => {
    const saved = { ...params, stopDataMissing: true };
    const elsewhere = mount(saved);
    // The list is still filtered, so Clear is offered; the filter itself is not named.
    expect(await screen.findByRole('button', { name: /^Clear/ })).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: 'Stop data missing' })).toBeNull();
    elsewhere.unmount();
    asksOfStops = true;
    try {
      mount(saved);
      expect(await screen.findByRole('checkbox', { name: 'Stop data missing' })).toBeChecked();
    } finally {
      asksOfStops = false;
    }
  });

  it('offers "Tracking number missing" only where the agency reports arrests by a day, and filters by it', async () => {
    const elsewhere = mount();
    await screen.findByRole('heading', { name: 'Arrests' });
    expect(screen.queryByRole('checkbox', { name: 'Tracking number missing' })).toBeNull();
    elsewhere.unmount();
    arrestNumberAsked = true;
    try {
      mount();
      await userEvent.click(await screen.findByRole('checkbox', { name: 'Tracking number missing' }));
      await userEvent.click(screen.getByRole('button', { name: 'Search' }));
      expect(asked().at(-1)?.url).toMatchObject({ trackingMissing: true, page: 1 });
    } finally {
      arrestNumberAsked = false;
    }
  });

  it.each([
    ['Magistrate due', 'magistrateDue', { magistrate: true, any: true }],
    ['Held past a limit', 'pastCustodyLimit', { magistrate: false, any: true }],
  ] as const)('offers "%s" only where the agency has that limit, and filters by it', async (name, key, limits) => {
    const elsewhere = mount({ ...params, [key]: true });
    // Another state's list from a saved address: still filtered, so Clear is offered, and the filter is not named.
    expect(await screen.findByRole('button', { name: /^Clear/ })).toBeInTheDocument();
    for (const filter of ['Magistrate due', 'Held past a limit'])
      expect(screen.queryByRole('checkbox', { name: filter })).toBeNull();
    elsewhere.unmount();
    arrestMagistrateLimitSet = limits.magistrate;
    arrestLimitsSet = limits.any;
    try {
      mount();
      await userEvent.click(await screen.findByRole('checkbox', { name }));
      expect(screen.queryByRole('checkbox', { name: 'Magistrate due' }) !== null).toBe(limits.magistrate);
      await userEvent.click(screen.getByRole('button', { name: 'Search' }));
      expect(asked().at(-1)?.url).toMatchObject({ [key]: true, page: 1 });
    } finally {
      arrestMagistrateLimitSet = false;
      arrestLimitsSet = false;
    }
  });

  it('offers "Juvenile needs someone" only to one who may see juveniles’ records, and filters by it', async () => {
    const elsewhere = mount({ ...params, juvenileDue: true });
    expect(await screen.findByRole('button', { name: /^Clear/ })).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: 'Juvenile needs someone' })).toBeNull();
    elsewhere.unmount();
    const before = permissions;
    permissions = [...before, 'restricted.juvenile'];
    try {
      mount();
      await userEvent.click(await screen.findByRole('checkbox', { name: 'Juvenile needs someone' }));
      await userEvent.click(screen.getByRole('button', { name: 'Search' }));
      expect(asked().at(-1)?.url).toMatchObject({ juvenileDue: true, page: 1 });
    } finally {
      permissions = before;
    }
  });

  it('applies the suspect text after a pause: the first pause adds a history entry, the next ones replace it', async () => {
    const { container } = mount();
    const box = screen.getByRole('searchbox', { name: 'Suspect name contains' });
    await userEvent.type(box, 'Rey');
    await waitFor(() => expect(navigate).toHaveBeenCalledTimes(1));
    await userEvent.type(box, 'es');
    await waitFor(() => expect(navigate).toHaveBeenCalledTimes(2));
    expect(asked()).toEqual([
      { q: 'Rey', url: expect.objectContaining({ page: 1 }), replace: false },
      { q: 'Reyes', url: expect.objectContaining({ page: 1 }), replace: true },
    ]);
    // The name is kept in the history entry's state, never in the URL.
    expect(asked().every((a) => !('q' in a.url))).toBe(true);
    expect(box).toHaveValue('Reyes');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('starts a new history entry for a pause after the user read the results, not one in the same burst', async () => {
    mount();
    const box = screen.getByRole('searchbox', { name: 'Suspect name contains' });
    await userEvent.type(box, 'Rey');
    await waitFor(() => expect(navigate).toHaveBeenCalledTimes(1));
    const later = Date.now() + 5_000;
    const now = vi.spyOn(Date, 'now').mockReturnValue(later);
    try {
      await userEvent.type(box, 'es');
      await waitFor(() => expect(navigate).toHaveBeenCalledTimes(2));
    } finally {
      now.mockRestore();
    }
    expect(asked().map((a) => [a.q, a.replace])).toEqual([
      ['Rey', false],
      ['Reyes', false],
    ]);
  });

  it('never sends an SSN or licence number, and says why', async () => {
    mount();
    const box = screen.getByRole('searchbox', { name: 'Suspect name contains' });
    await userEvent.type(box, '123-45-6789');
    expect(await screen.findByText(/never searched here/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(asked().every((s) => s.q === undefined)).toBe(true);
    // Clear is offered while the box holds the refused term, though nothing was applied.
    expect(screen.getByRole('button', { name: 'Clear' })).toBeInTheDocument();
  });
});

describe('the notice after a delete', () => {
  beforeEach(() => {
    navigate.mockClear();
    restored.length = 0;
    restoreAnswer = undefined;
    routerState = { arrestDeleted: { id: 'a1', recordNumber: 30001 } };
  });
  afterEach(() => {
    routerState = {};
  });

  it('restores with Undo, makes this list entry forget the delete, then opens the arrest', async () => {
    mount();
    expect(screen.getByText(/Arrest #30001 deleted\./)).toBeInTheDocument();
    // Read out: the notice takes focus once the list entry has forgotten it.
    await waitFor(() => expect(screen.getByText(/Arrest #30001 deleted\./).closest('[tabindex="-1"]')).toHaveFocus());
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    await waitFor(() => expect(navigate).toHaveBeenCalledTimes(2));
    expect(restored).toEqual(['a1']);
    // First the list entry's state is cleared in place, so Back or a reload does not offer Undo again.
    expect(navigate.mock.calls[0]?.[0]).toMatchObject({ to: '/arrests', state: {}, replace: true });
    expect(navigate.mock.calls[1]?.[0]).toMatchObject({ to: '/arrests/$arrestId', params: { arrestId: 'a1' } });
  });

  it('keeps focus on what went wrong when Undo fails', async () => {
    restoreAnswer = new Error('offline');
    mount();
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    const message = await screen.findByText(/Could not restore arrest #30001/);
    await waitFor(() => expect(message.closest('[tabindex="-1"]')).toHaveFocus());
  });
});
