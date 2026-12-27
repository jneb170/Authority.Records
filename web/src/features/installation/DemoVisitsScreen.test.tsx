// The Demo visits screen with the API replaced: who came, how long, from where and as whom; what is not known said so; the
// project's own checks on request only; and the page asked for.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { DemoVisit } from './demoVisitsApi';

const mock = vi.hoisted(() => ({
  get: vi.fn<(path: string, query: unknown) => Promise<unknown>>(),
  navigate: vi.fn<(to: { search: (previous: object) => object }) => void>(),
}));
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: (path: string, o: { params: { query: unknown } }) => mock.get(path, o.params.query) },
  unwrap: (call: () => Promise<unknown>) => call(),
}));
vi.mock('@tanstack/react-router', () => ({ useNavigate: () => mock.navigate }));

const { DemoVisitsScreen } = await import('./DemoVisitsScreen');
const { demoVisitsParams, demoVisitsSearch, placeOf, stayed } = await import('./demoVisitsApi');

const now = Date.now();
const ago = (minutes: number) => new Date(now - minutes * 60_000).toISOString();
const plano: DemoVisit = {
  id: 'v-1',
  startedUtc: ago(95),
  lastActiveUtc: ago(53),
  roles: 'Supervisor, Patrol officer',
  address: '8.8.8.8',
  city: 'Plano',
  region: 'Texas',
  country: 'United States',
};
const nowhere: DemoVisit = {
  id: 'v-2',
  startedUtc: ago(2),
  lastActiveUtc: ago(1),
  roles: 'Records clerk',
  address: null,
  city: null,
  region: null,
  country: null,
};
const answer = (items: DemoVisit[], totalCount = items.length, pageNumber = 1) => ({
  visits: { items, totalCount, pageNumber, pageSize: 50 },
  visitorsLastSevenDays: totalCount,
  automaticChecks: 12,
});

function show(search: object = {}) {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <DemoVisitsScreen params={demoVisitsParams(demoVisitsSearch.parse(search))} />
    </QueryClientProvider>,
  );
}
const rowOf = async (text: string) => {
  const row = (await screen.findByText(text)).closest<HTMLElement>('[role="row"], tr');
  if (!row) throw new Error(`No row holds "${text}".`);
  return row;
};
/** The search parameters the last navigation leads to. */
const goesTo = (from: object) => mock.navigate.mock.lastCall?.[0].search(from);

beforeEach(() => {
  mock.get.mockReset();
  mock.navigate.mockReset();
});

describe('the Demo visits screen', () => {
  it('says who came, for how long, from where and as whom, credits the data, and passes axe', async () => {
    mock.get.mockResolvedValue(answer([nowhere, plano]));
    const { container } = show();

    const visitor = await rowOf('Plano, Texas, United States');
    expect(visitor).toHaveTextContent('42 minutes');
    expect(visitor).toHaveTextContent('Plano, Texas, United States');
    expect(visitor).toHaveTextContent('8.8.8.8');
    expect(visitor).toHaveTextContent('Supervisor, Patrol officer');
    const unknown = await rowOf('Records clerk');
    expect(unknown).toHaveTextContent('Here now');
    expect(unknown.textContent.match(/Unknown/g)).toHaveLength(2);
    expect(screen.getByText('2 visits in the last 7 days')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'IP Geolocation by DB-IP' })).toHaveAttribute('href', 'https://db-ip.com');
    expect(mock.get).toHaveBeenCalledWith('/api/v1/installation/demo-visits', {
      automatic: false,
      page: 1,
      pageSize: 50,
    });
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows the project’s own checks on request, from their first page', async () => {
    const u = userEvent.setup();
    mock.get.mockResolvedValue(answer([]));
    show();
    expect(await screen.findByText('Nobody has tried the demo yet.')).toBeInTheDocument();
    expect(screen.getByText('Nobody in the last 7 days')).toBeInTheDocument();

    await u.click(screen.getByRole('checkbox', { name: 'Show the project’s own automatic checks instead (12)' }));

    expect(goesTo({ page: 3, size: 25 })).toEqual({ checks: true, page: undefined, size: 25 });
  });

  it('asks for the page and the checks its address names', async () => {
    const u = userEvent.setup();
    mock.get.mockResolvedValue(answer([plano], 60, 2));
    show({ page: 2, size: 25, checks: true });

    expect(await screen.findByText('26–50 of 60')).toBeInTheDocument();
    expect(mock.get).toHaveBeenCalledWith('/api/v1/installation/demo-visits', {
      automatic: true,
      page: 2,
      pageSize: 25,
    });
    expect(screen.getByRole('checkbox', { name: /automatic checks/ })).toBeChecked();
    await u.click(screen.getByRole('button', { name: 'Next page' }));
    expect(goesTo({ page: 2, size: 25, checks: true })).toEqual({ page: 3, size: 25, checks: true });
    await u.click(screen.getByRole('checkbox', { name: /automatic checks/ }));
    expect(goesTo({ page: 2, checks: true })).toEqual({ page: undefined, checks: undefined });
  });

  it('names the page the server gave when its address asks for one past the last', async () => {
    mock.get.mockResolvedValue(answer([plano, nowhere], 2, 1));
    show({ page: 9 });
    expect(await screen.findByText('1–2 of 2')).toBeInTheDocument();
  });

  it('says why when the server refuses the list', async () => {
    mock.get.mockRejectedValue(new ApiProblem(500, { title: 'Something went wrong.', status: 500 }));
    show();
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load the visits');
  });
});

describe('how long a visit lasted', () => {
  const visit = (minutes: number, lastAgo = 60) => ({
    startedUtc: ago(lastAgo + minutes),
    lastActiveUtc: ago(lastAgo),
  });

  it.each([
    [0.5, 'Under a minute'],
    [1, '1 minute'],
    [59, '59 minutes'],
    [60, '1 h 0 min'],
    [135, '2 h 15 min'],
  ])('of %s minutes', (minutes, words) => expect(stayed(visit(minutes), now)).toBe(words));

  it('is not said while they may still be there', () => {
    expect(stayed(visit(30, 4), now)).toBe('Here now');
    expect(stayed(visit(30, 6), now)).toBe('30 minutes');
  });
});

describe('the place of a visit', () => {
  it.each([
    [{ city: 'Singapore', region: null, country: 'Singapore' }, 'Singapore'],
    [{ city: null, region: null, country: 'Switzerland' }, 'Switzerland'],
    [{ city: null, region: null, country: null }, undefined],
  ])('is what is known of it: %o', (visit, words) => expect(placeOf(visit)).toBe(words));
});
