// Public outputs with the router and the API replaced: what waits for issue, each with whether the reader may issue it
// as the server answered; what was issued, with its output number, its SHA-256, a download of its stored file, the issue
// it replaces and a correction prepared from the same day or table and period; and the two prepare screens, which
// prepare only when Prepare is pressed and open what they prepared.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { IssuedSummary, PreparedSummary, PublicTableDefinition } from './api';

const navigate = vi.fn((nav: unknown) => {
  void nav;
  return Promise.resolve();
});
vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    to,
    search,
  }: {
    children: ReactNode;
    to: string;
    search?: Record<string, string | undefined>;
  }) => {
    const query = new URLSearchParams(
      Object.entries(search ?? {}).filter((e): e is [string, string] => e[1] !== undefined),
    ).toString();
    return <a href={`/app${to}${query ? `?${query}` : ''}`}>{children}</a>;
  },
  useNavigate: () => navigate,
  useRouterState: ({ select }: { select: (s: { location: { state: Record<string, unknown> } }) => unknown }) =>
    select({ location: { state: {} } }),
}));
vi.mock('../../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'UTC', timeDisplayFormat: '24h' }, error: null }),
}));

const tables: PublicTableDefinition[] = [
  {
    key: 'offenses-by-month',
    title: 'Offenses by category and month',
    unit: 'Offenses',
    rowHeading: 'Category',
    periods: ['Month', 'Quarter', 'Year'],
    reads: ['incident.read'],
    demographic: false,
    counting: 'Offenses: each NIBRS Group A offense.',
  },
  {
    key: 'victims-by-sex',
    title: 'Victims by sex',
    unit: 'Victims',
    rowHeading: 'Sex',
    periods: ['Year'],
    reads: ['incident.read'],
    demographic: true,
    counting: 'Victims: each person.',
  },
];
const prepared: PreparedSummary[] = [
  {
    id: 'p1',
    kind: 'MediaBlotter',
    version: 'v',
    date: '2026-12-06',
    table: null,
    period: null,
    from: null,
    to: null,
    entries: 7,
    held: 0,
    preparedAtUtc: '2026-12-07T15:00:00',
    preparedBy: 'Morgan Ashby',
    preparedByYou: false,
    mayIssue: true,
  },
  {
    id: 'p2',
    kind: 'PublicStatistics',
    version: 'v',
    date: null,
    table: 'victims-by-sex',
    period: 'Year',
    from: '2025-01-01',
    to: '2025-12-31',
    entries: 4,
    held: 0,
    preparedAtUtc: '2026-12-07T15:30:00',
    preparedBy: 'Demo Visitor 0001',
    preparedByYou: true,
    mayIssue: false,
  },
];
const issued: IssuedSummary[] = [
  {
    id: 'i2',
    kind: 'MediaBlotter',
    date: '2026-12-05',
    table: null,
    period: null,
    from: null,
    to: null,
    outputNumber: 'PUB-2026-000002',
    sha256: 'b'.repeat(64),
    entries: 6,
    issuedAtUtc: '2026-12-06T17:00:00',
    issuedBy: 'Casey Lund',
    preparedBy: 'Morgan Ashby',
    replacesId: 'i1',
    preparedId: 'p0',
  },
  {
    id: 'i1',
    kind: 'MediaBlotter',
    date: '2026-12-05',
    table: null,
    period: null,
    from: null,
    to: null,
    outputNumber: 'PUB-2026-000001',
    sha256: 'a'.repeat(64),
    entries: 5,
    issuedAtUtc: '2026-12-06T09:00:00',
    issuedBy: 'Casey Lund',
    preparedBy: 'Morgan Ashby',
    replacesId: null,
    preparedId: 'p00',
  },
];

const statisticsAsked: unknown[] = [];
const blottersAsked: unknown[] = [];
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  publicTablesQuery: { queryKey: ['public-outputs', 'tables'], queryFn: () => Promise.resolve(tables) },
  preparedListQuery: { queryKey: ['public-outputs', 'prepared'], queryFn: () => Promise.resolve(prepared) },
  issuedListQuery: { queryKey: ['public-outputs', 'issued'], queryFn: () => Promise.resolve(issued) },
  prepareBlotter: (body: unknown) => {
    blottersAsked.push(body);
    return Promise.resolve({ id: 'new-blotter' });
  },
  prepareStatistics: (body: unknown) => {
    statisticsAsked.push(body);
    return Promise.resolve({ id: 'new-table' });
  },
}));

const { PublicOutputsScreen } = await import('./PublicOutputsScreen');
const { PrepareBlotterScreen } = await import('./PrepareBlotterScreen');
const { PrepareStatisticsScreen } = await import('./PrepareStatisticsScreen');

const mount = (node: ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {node}
    </QueryClientProvider>,
  );

beforeEach(() => {
  navigate.mockClear();
  blottersAsked.length = 0;
  statisticsAsked.length = 0;
  vi.useRealTimers();
});

it('lists what waits for issue, as the server says who may issue it', async () => {
  const { container } = mount(<PublicOutputsScreen />);
  const waiting = await screen.findByRole('grid', { name: 'Waiting for issue' });
  const blotter = await within(waiting).findByRole('row', { name: /Media blotter, Dec 6, 2026/ });
  expect(blotter).toHaveTextContent('You may issue it');
  expect(blotter).toHaveTextContent('by Morgan Ashby');
  const table = within(waiting).getByRole('row', { name: /Victims by sex, 2025/ });
  expect(table).toHaveTextContent('Another person issues it');
  expect(table).toHaveTextContent('by you');
  expect((await axe(container)).violations).toEqual([]);
});

it('lists what was issued with its file, the issue it replaces, and a correction', async () => {
  mount(<PublicOutputsScreen />);
  const list = await screen.findByRole('grid', { name: 'Issued' });
  const correction = await within(list).findByRole('row', { name: /PUB-2026-000002/ });
  expect(correction).toHaveTextContent('Replaces the output issued at');
  expect(correction).toHaveTextContent('(PUB-2026-000001)');
  expect(correction).toHaveTextContent('b'.repeat(64));
  expect(within(correction).getByRole('button', { name: 'Download' })).toBeInTheDocument();
  expect(within(correction).getByRole('link', { name: /Prepare a correction/ })).toHaveAttribute(
    'href',
    '/app/reports/public/blotter?date=2026-12-05',
  );
  expect(within(list).getByRole('row', { name: /^PUB-2026-000001/ })).not.toHaveTextContent('Replaces the output');
});

it('prepares a blotter only when asked, for yesterday unless told, and opens it', async () => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(Date.UTC(2026, 11, 8, 12));
  const user = userEvent.setup();
  mount(<PrepareBlotterScreen search={{}} />);
  const day = await screen.findByLabelText(/Day/);
  expect(day).toHaveValue('2026-12-07');
  expect(blottersAsked).toEqual([]);
  await user.clear(day);
  await user.type(day, '2026-12-09');
  await user.click(screen.getByRole('button', { name: 'Prepare' }));
  expect(screen.getByText('Choose today or an earlier day.')).toBeInTheDocument();
  expect(blottersAsked).toEqual([]);
  await user.clear(day);
  await user.type(day, '2026-12-05');
  await user.click(screen.getByRole('button', { name: 'Prepare' }));
  expect(blottersAsked).toEqual([{ date: '2026-12-05' }]);
  expect(navigate).toHaveBeenCalledWith({ to: '/reports/public/prepared/$id', params: { id: 'new-blotter' } });
});

it('prepares a table for an ended period, from a correction’s link', async () => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(Date.UTC(2026, 11, 8, 12));
  const user = userEvent.setup();
  const { container } = mount(
    <PrepareStatisticsScreen search={{ table: 'offenses-by-month', period: 'Month', start: '2026-10-01' }} />,
  );
  await screen.findByText('Offenses: each NIBRS Group A offense.');
  expect(screen.getByRole('button', { name: /Period/ })).toHaveTextContent('October 2026');
  expect(statisticsAsked).toEqual([]);
  await user.click(screen.getByRole('button', { name: 'Prepare' }));
  expect(statisticsAsked).toEqual([{ table: 'offenses-by-month', period: 'Month', start: '2026-10-01' }]);
  expect(navigate).toHaveBeenCalledWith({ to: '/reports/public/prepared/$id', params: { id: 'new-table' } });
  expect((await axe(container)).violations).toEqual([]);
});

it('opens a correction of a period older than those offered on that period, for its own kind only', async () => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(Date.UTC(2026, 11, 8, 12));
  const user = userEvent.setup();
  mount(<PrepareStatisticsScreen search={{ table: 'offenses-by-month', period: 'Month', start: '2020-03-01' }} />);
  await screen.findByText('Offenses: each NIBRS Group A offense.');
  expect(screen.getByRole('button', { name: /Period/ })).toHaveTextContent('March 2020');
  await user.click(screen.getByRole('button', { name: /For/ }));
  await user.click(await screen.findByRole('option', { name: 'A quarter' }));
  expect(screen.getByRole('button', { name: /Period/ })).toHaveTextContent('Q3 2026');
});

it('offers a demographic table for a year only, and the last year by default', async () => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(Date.UTC(2026, 11, 8, 12));
  const user = userEvent.setup();
  mount(<PrepareStatisticsScreen search={{ table: 'victims-by-sex', period: 'Month' }} />);
  await screen.findByText('Victims: each person.');
  expect(screen.getByRole('button', { name: /For/ })).toHaveTextContent('A year');
  expect(screen.getByRole('button', { name: /Period/ })).toHaveTextContent('2025');
  await user.click(screen.getByRole('button', { name: 'Prepare' }));
  expect(statisticsAsked).toEqual([{ table: 'victims-by-sex', period: 'Year', start: '2025-01-01' }]);
});
