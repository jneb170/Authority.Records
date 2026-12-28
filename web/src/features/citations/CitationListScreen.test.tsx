// The citation list with the router and the API replaced: the description search goes to the history entry's state
// and the list query, never the URL, and the defendant column comes from the citation's own snapshot.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Citation, CitationListParams } from './api';

type Nav = {
  search: (prev: object) => Record<string, unknown>;
  state: (prev: object) => Record<string, unknown>;
  replace?: boolean;
};
const navigate = vi.fn<(nav: Nav) => void>();
let routerState: { citationDescription?: string; citationDeleted?: { id: string; recordNumber: number } } = {};
const restored: string[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
  useRouterState: ({ select }: { select: (s: { location: { state: object } }) => unknown }) =>
    select({ location: { state: routerState } }),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      lockTimeoutSeconds: 600,
      hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
    },
    error: null,
  }),
}));
let permissions = ['citation.read'];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

const rows: Partial<Citation>[] = [
  {
    id: 'c1',
    recordNumber: 40001,
    citationNum: 'TX-0001',
    description: 'Speeding in a school zone',
    issueDate: '2026-11-20T14:05:00',
    issuedAtZone: 'America/Chicago',
    issuedAtTimeUnknown: false,
    isIssued: true,
    isLocked: false,
    // The name record has since changed: the list shows the citation as written.
    defendantName: 'Changed, Later',
    atTimeOfName: {
      sourceNameId: 'n1',
      sourceNameRecordNumber: 20001,
      nameType: 'Person',
      lastOrBusinessName: 'Reyes',
      firstName: 'Ana',
      middleName: 'M',
      isCitizen: true,
    },
  },
  {
    id: 'c2',
    recordNumber: 40002,
    citationNum: undefined,
    description: '',
    issueDate: '2026-11-21T00:00:00',
    issuedAtZone: 'America/Chicago',
    issuedAtTimeUnknown: true,
    isIssued: false,
    isLocked: true,
    lockedByUserId: 'me',
    defendantName: '',
    atTimeOfName: null,
  },
];
/** When set, the restore fails. */
let restoreFails = false;
const listAsked: { params: CitationListParams; description: string | undefined }[] = [];
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  restoreCitation: (cid: string) => {
    restored.push(cid);
    return restoreFails ? Promise.reject(new Error('offline')) : Promise.resolve();
  },
  citationListQuery: (params: CitationListParams, description: string | undefined) => {
    listAsked.push({ params, description });
    return {
      queryKey: ['citations', 'list', params, description ?? null],
      queryFn: () => Promise.resolve({ items: rows, pageNumber: 1, pageSize: 50, totalCount: rows.length }),
    };
  },
}));

let asksOfStops = false;
vi.mock('../field-contacts/StopQuestion', () => ({ useAsksOfStops: () => asksOfStops }));

const { CitationListScreen } = await import('./CitationListScreen');

const params: CitationListParams = { sort: 'num', desc: true, page: 1, size: 50 };

function mount(p: CitationListParams = params) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <CitationListScreen params={p} />
    </QueryClientProvider>,
  );
}

describe('the citation list', () => {
  beforeEach(() => {
    navigate.mockClear();
    listAsked.length = 0;
    routerState = {};
    permissions = ['citation.read'];
  });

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

  it('offers the CSV export only with records.export and citation.read', async () => {
    permissions = ['citation.read', 'name.read'];
    const { unmount } = mount();
    await screen.findByText('Reyes, Ana M');
    expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();
    unmount();
    permissions = ['records.export'];
    const second = mount();
    expect(screen.queryByRole('button', { name: 'Export to CSV' })).not.toBeInTheDocument();
    second.unmount();
    permissions = ['citation.read', 'name.read', 'records.export'];
    mount();
    expect(await screen.findByRole('button', { name: 'Export to CSV' })).toBeInTheDocument();
  });

  it('shows the defendant as cited, from the snapshot, and says when none was recorded', async () => {
    permissions = ['citation.read', 'name.read'];
    const { container } = mount();
    expect(await screen.findByText('Reyes, Ana M')).toBeInTheDocument();
    expect(screen.queryByText('Changed, Later')).not.toBeInTheDocument();
    expect(screen.getByText('Not recorded')).toBeInTheDocument();
    // The record number names the row; a citation without a number shows a dash.
    expect(screen.getByRole('rowheader', { name: '40002' })).toBeInTheDocument();
    expect(screen.getByRole('rowheader', { name: '40001' })).toBeInTheDocument();
    expect(screen.getByText('TX-0001')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('has no defendant column without name.read', async () => {
    mount();
    await screen.findByText('TX-0001');
    expect(screen.queryByRole('columnheader', { name: /Defendant/ })).not.toBeInTheDocument();
    expect(screen.queryByText('Reyes, Ana M')).not.toBeInTheDocument();
    expect(screen.queryByText('Not recorded')).not.toBeInTheDocument();
  });

  it('starts a new history entry for a search typed after reading the results, and trims what it keeps', async () => {
    let now = 1_000_000;
    const clock = vi.spyOn(Date, 'now').mockImplementation(() => now);
    try {
      mount();
      const box = screen.getByRole('searchbox', { name: 'Description contains' });
      await userEvent.type(box, 'theft ');
      await waitFor(() => expect(navigate).toHaveBeenCalledTimes(1));
      now += 10_000;
      await userEvent.clear(box);
      await userEvent.type(box, 'assault');
      await waitFor(() => expect(navigate).toHaveBeenCalledTimes(2));
      const calls = navigate.mock.calls.map(([nav]) => ({ state: nav.state({}), replace: nav.replace }));
      expect(calls).toEqual([
        { state: { citationDescription: 'theft' }, replace: false },
        { state: { citationDescription: 'assault' }, replace: false },
      ]);
    } finally {
      clock.mockRestore();
    }
  });

  it('puts the description in the history entry, never in the URL: the first pause pushes, the next replace', async () => {
    mount();
    const box = screen.getByRole('searchbox', { name: 'Description contains' });
    await userEvent.type(box, 'speed');
    await waitFor(() => expect(navigate).toHaveBeenCalledTimes(1));
    await userEvent.type(box, 'ing');
    await waitFor(() => expect(navigate).toHaveBeenCalledTimes(2));
    const calls = navigate.mock.calls.map(([nav]) => ({
      search: nav.search({}),
      state: nav.state({}),
      replace: nav.replace,
    }));
    expect(calls).toEqual([
      { search: { page: 1 }, state: { citationDescription: 'speed' }, replace: false },
      { search: { page: 1 }, state: { citationDescription: 'speeding' }, replace: true },
    ]);
    for (const c of calls) expect(JSON.stringify(c.search)).not.toContain('speed');
  });

  it('sends the description from the history entry to the list query', async () => {
    routerState = { citationDescription: 'school zone' };
    mount();
    expect(screen.getByRole('searchbox', { name: 'Description contains' })).toHaveValue('school zone');
    await screen.findByText('TX-0001');
    expect(listAsked.at(-1)?.description).toBe('school zone');
    expect(screen.getByRole('button', { name: 'Clear' })).toBeInTheDocument();
    expect(screen.getByText('1 filter applied')).toBeInTheDocument();
  });

  it('clears the description from the history entry on Clear', async () => {
    routerState = { citationDescription: 'school zone' };
    mount();
    await screen.findByText('TX-0001');
    await userEvent.click(screen.getByRole('button', { name: 'Clear' }));
    expect(navigate).toHaveBeenCalledTimes(1);
    expect(navigate.mock.calls[0]?.[0].state({ citationDescription: 'school zone' })).toEqual({
      citationDescription: undefined,
    });
  });

  it('applies the dates and Issued only on Search', async () => {
    mount();
    await userEvent.type(screen.getByLabelText('Issued from'), '2026-11-01');
    expect(navigate).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(navigate).toHaveBeenCalledTimes(1);
    expect(navigate.mock.calls[0]?.[0].search({})).toMatchObject({ from: '2026-11-01', page: 1 });
  });

  it('flags an issued row that needs correction, on any filter, and offers New only with citation.write', async () => {
    const first = rows[0] ?? {};
    rows[0] = { ...first, needsCorrection: true };
    try {
      mount();
      expect(await screen.findByText('Needs correction')).toBeInTheDocument();
      expect(screen.queryByRole('link', { name: /New citation/ })).not.toBeInTheDocument();
    } finally {
      // Restored even when an assertion fails, so the other tests see the rows as declared.
      rows[0] = first;
    }
  });

  it('offers New citation with citation.write', async () => {
    permissions = ['citation.read', 'citation.write'];
    mount();
    // The React create screen now, not the classic page (the router's Link is replaced in this test).
    expect(await screen.findByRole('link', { name: /New citation/ })).toBeInTheDocument();
  });
});

describe('after a citation is deleted from its record', () => {
  beforeEach(() => {
    navigate.mockClear();
    restored.length = 0;
    permissions = ['citation.read'];
  });
  afterEach(() => {
    routerState = {};
    restoreFails = false;
  });

  it('says why when Undo fails, with focus there, and opens nothing', async () => {
    restoreFails = true;
    routerState = { citationDeleted: { id: 'c9', recordNumber: 40009 } };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Undo' }));
    expect(await screen.findByText(/Could not restore citation #40009/)).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByText(/Could not restore citation #40009/).closest('[tabindex="-1"]')).toHaveFocus(),
    );
    expect(navigate).not.toHaveBeenCalledWith(expect.objectContaining({ to: '/citations/$citationId' }));
    expect(screen.getByRole('button', { name: 'Undo' })).toBeEnabled();
  });

  it('says so once, clearing the history entry’s state, and Undo restores and opens the citation', async () => {
    routerState = { citationDeleted: { id: 'c9', recordNumber: 40009 } };
    const { container } = mount();
    expect(await screen.findByText(/Citation #40009 deleted\./)).toBeInTheDocument();
    // The state is cleared at once, so Back or a reload does not say it again.
    await waitFor(() => expect(navigate).toHaveBeenCalledWith(expect.objectContaining({ state: {}, replace: true })));
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    await waitFor(() => expect(restored).toEqual(['c9']));
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({ to: '/citations/$citationId', params: { citationId: 'c9' } }),
    );
  });

  it('says nothing without a deleted citation in the history entry', async () => {
    mount();
    await screen.findByText('TX-0001');
    expect(screen.queryByText(/deleted\./)).toBeNull();
  });
});
