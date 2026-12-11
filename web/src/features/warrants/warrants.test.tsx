// The warrant screens with the router and the API replaced: the list's URL rules (no number in it), the words for the
// server's values, and the warrant page: the status sentence first, the cautions in the alert style before the facts,
// the pack check, the history in date order, and no link rows for a type the reader cannot read.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Warrant } from './api';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle' }),
}));

let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', lockTimeoutSeconds: 600, hotkeys: [] },
  }),
}));

let warrant: Warrant;
/** When set, every read of the warrant fails with it (a read again that goes wrong). */
let readFails: unknown;
vi.mock('./api', async (original) => {
  const { options } = await import('./testWarrant');
  return {
    ...(await original<typeof import('./api')>()),
    warrantQuery: (id: string) => ({
      queryKey: ['warrants', 'detail', id],
      queryFn: () => (readFails ? Promise.reject(readFails) : Promise.resolve(warrant)),
    }),
    warrantOptionsQuery: () => ({ queryKey: ['warrants', 'options'], queryFn: () => Promise.resolve(options) }),
  };
});
vi.mock('../locations/api', () => ({
  displayNamesQuery: () => ({ queryKey: ['users'], queryFn: () => Promise.resolve({ u2: 'Officer Diaz' }) }),
}));

const { WarrantScreen } = await import('./WarrantScreen');
const { timeline } = await import('./warrantSections');
const { ApiProblem } = await import('../../api/problems');
const { warrantListSearch, withDefaults, readWarrantTyped, worklistParams, worklistSearch } =
  await import('./listSearch');
const { searchBody } = await import('./api');
const { attentionLabel, bondText, cautionText, statusLabel } = await import('./labels');
const { aWarrant, sentence } = await import('./testWarrant');

function mount(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
}

describe('the list URL', () => {
  it('shows active warrants, newest received first, and falls back for values it does not know', () => {
    const search = warrantListSearch.parse({ status: 'Whatever', needs: 'x', owner: 'Mine', size: 7, sort: 'name' });
    expect(withDefaults(search)).toEqual(
      expect.objectContaining({
        status: 'Active',
        needs: undefined,
        owner: undefined,
        sort: 'received',
        desc: true,
        page: 1,
        size: 50,
      }),
    );
    expect(withDefaults(warrantListSearch.parse({ status: 'All' })).status).toBe('All');
  });

  it('never reads a number from the URL; the typed one, from history state, goes in the POST body only', () => {
    expect('q' in warrantListSearch.shape).toBe(false);
    expect(readWarrantTyped({ q: 60012 }).q).toBe('60012');
    expect(readWarrantTyped({ q: 'x'.repeat(51) }).q).toBeUndefined();
    const body = searchBody({ ...withDefaults(warrantListSearch.parse({ needs: 'clear' })), q: 'CPF-1' });
    expect(body).toMatchObject({ search: 'CPF-1', status: ['Active'], stateClearPending: true, sort: 'received' });
    expect(searchBody(withDefaults(warrantListSearch.parse({ status: 'All' }))).status).toBeUndefined();
  });

  it('turns the worklist window into the server’s due-within filter, 30 days by default', () => {
    expect(searchBody(worklistParams(worklistSearch.parse({})))).toMatchObject({
      validationDueWithinDays: 30,
      status: undefined,
      descending: false,
    });
    expect(worklistParams(worklistSearch.parse({ within: 0 })).dueWithin).toBe(0);
    expect(worklistParams(worklistSearch.parse({ within: 45 })).dueWithin).toBe(30);
  });
});

describe('the words for the server values', () => {
  it('names statuses, flags, the bond and the cautions, and a value it does not know as the server spells it', () => {
    expect(statusLabel('ReturnedUnserved')).toBe('Returned unserved');
    expect(attentionLabel('state-clear-pending')).toBe('State file clear pending');
    expect(attentionLabel('something-new')).toBe('something-new');
    expect(bondText(aWarrant().bond)).toBe('$1,500.00 cash or surety');
    expect(bondText({ kind: 'NoBond', amount: null, bondTypeId: null, bondTypeLabel: null, note: null })).toBe(
      'No bond',
    );
    expect(cautionText(aWarrant().cautions[0] as Warrant['cautions'][number])).toBe('Armed and dangerous (CMC 00)');
  });
});

describe('the warrant page', () => {
  afterEach(() => {
    readFails = undefined;
  });

  it('puts the status sentence first and the cautions before the facts, with the pack check and history', async () => {
    permissions = ['warrant.read', 'records.read'];
    warrant = aWarrant();
    const { container } = mount(<WarrantScreen id="w1" />);

    expect(await screen.findByText(sentence)).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'Warrant #60012' })).toBeInTheDocument();
    const headings = screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent);
    expect(headings.slice(0, 3)).toEqual(['Status', 'Caution', 'The warrant']);
    expect(
      within(screen.getByRole('region', { name: 'Caution' })).getByText('Armed and dangerous (CMC 00)'),
    ).toBeInTheDocument();
    expect(screen.getByText(/lacks what a wanted person entry needs: height, eye colour/)).toBeInTheDocument();
    // The history in date order: the attempt of the 18th before the confirmation of the 20th.
    const history = within(screen.getByRole('region', { name: 'History' })).getAllByRole('listitem');
    expect(history.map((li) => li.textContent?.split(',')[0])).toEqual([
      'Service attempt',
      "Confirmed with the court's clerk (Municipal clerk)",
    ]);
    // Without incident, citation or case read, the links the server withholds are not shown at all, never "None".
    expect(screen.queryByRole('region', { name: 'Where it came from' })).toBeNull();
    // A reader is offered nothing to record and no Modify.
    expect(screen.queryByRole('region', { name: 'Record what happened' })).toBeNull();
    expect(screen.queryByRole('button', { name: /Modify/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows the case row only for a reader of cases and incidents, and no case row for case.read alone', async () => {
    warrant = aWarrant({ linkedCase: { id: 'c1', recordNumber: 24001 } as Warrant['linkedCase'] });
    permissions = ['warrant.read', 'case.read', 'incident.read'];
    const both = mount(<WarrantScreen id="w1" />);
    expect(await screen.findByText('The case of incident #24001')).toBeInTheDocument();
    expect(screen.getByText('Case')).toBeInTheDocument();
    both.unmount();
    // The server withholds the case without incident.read: no case row, never a "None" for it.
    permissions = ['warrant.read', 'case.read'];
    mount(<WarrantScreen id="w1" />);
    expect(await screen.findByRole('heading', { level: 1, name: /Warrant #/ })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Where it came from' })).toBeNull();
    expect(screen.queryByText('Case')).toBeNull();
  });

  it('offers a writer Modify on an active warrant and on a closed one (whose notes and paper location still change)', async () => {
    permissions = ['warrant.read', 'warrant.write', 'name.read'];
    warrant = aWarrant();
    const active = mount(<WarrantScreen id="w1" />);
    expect(await screen.findByRole('button', { name: /^Modify/ })).toBeInTheDocument();
    active.unmount();
    warrant = aWarrant({ status: 'Served', attention: [], statusSentence: 'Served: no longer active.' });
    mount(<WarrantScreen id="w1" />);
    expect(await screen.findByRole('button', { name: /^Modify/ })).toBeInTheDocument();
  });

  it('keeps the warrant on screen when a read again fails, and says so', async () => {
    permissions = ['warrant.read'];
    warrant = aWarrant();
    readFails = new ApiProblem(500, { code: 'server-error', title: 'Server error' });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    // What an earlier read put in the cache; mounting reads it again, and that read fails.
    client.setQueryData(['warrants', 'detail', 'w1'], warrant);
    render(
      <QueryClientProvider client={client}>
        <WarrantScreen id="w1" />
      </QueryClientProvider>,
    );
    expect(await screen.findByText(/Could not read the warrant again/)).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'Warrant #60012' })).toBeInTheDocument();
    expect(screen.getByText(sentence)).toBeInTheDocument();
  });

  it('withdraws the warrant when a read again is refused: the server decides who may see it', async () => {
    permissions = ['warrant.read'];
    warrant = aWarrant();
    readFails = new ApiProblem(403, { code: 'forbidden', title: 'Forbidden', detail: 'You may not read warrants.' });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    client.setQueryData(['warrants', 'detail', 'w1'], warrant);
    render(
      <QueryClientProvider client={client}>
        <WarrantScreen id="w1" />
      </QueryClientProvider>,
    );
    expect(await screen.findByText('You may not read warrants.')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 1, name: 'Warrant #60012' })).toBeNull();
    expect(screen.queryByText(sentence)).toBeNull();
  });

  it('orders the history by the instant, not by the local clock, across the hour the clocks repeat', () => {
    // 06:45Z is 01:45 CDT and 07:15Z is 01:15 CST on 1 November 2026: the later one reads earlier on the clock.
    const w = aWarrant();
    const confirmation = w.history.confirmations[0] as Warrant['history']['confirmations'][number];
    w.history = {
      ...w.history,
      attempts: [],
      confirmations: [
        { ...confirmation, id: 'late', confirmedAtUtc: '2026-11-01T07:15:00' },
        { ...confirmation, id: 'early', confirmedAtUtc: '2026-11-01T06:45:00' },
      ],
    };
    const keys = timeline(w, undefined, { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }).map((l) => l.key);
    expect(keys).toEqual(['c:early', 'c:late']);
  });

  it('says not to act in the alert style when validation found the warrant no longer valid', async () => {
    permissions = ['warrant.read'];
    warrant = aWarrant({
      attention: ['found-no-longer-valid'],
      statusSentence:
        'Validation on 2026-11-30 found this warrant no longer valid: do not act on it; confirm with the court.',
    });
    mount(<WarrantScreen id="w1" />);
    expect(await screen.findByText(/do not act on it/)).toBeInTheDocument();
    expect(screen.getByText('Found no longer valid')).toBeInTheDocument();
  });
});
