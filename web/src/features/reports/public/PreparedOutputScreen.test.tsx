// A prepared public output with the router and the API replaced: a blotter's rows exactly as the server says they print,
// "Not printed" where it prints nothing, the count left out for its preparer, held rows decided by preparing again with
// the decisions, Issue only where the server says the reader may issue it (confirmed first, with the version read), a
// changed output offering to prepare it again, and a table's figures shown as the server words them, never recomputed.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { PreparedBlotter, PreparedOutput, PreparedStatistics } from './api';

const navigate = vi.fn((nav: unknown) => {
  void nav;
  return Promise.resolve();
});
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
  useNavigate: () => navigate,
}));
vi.mock('../../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));

const id = '0b6d1c2e-0000-4000-8000-000000000001';
const blotter: PreparedBlotter = {
  id,
  version: 'v-1',
  date: '2026-12-06',
  fingerprint: 'f',
  status: 'Prepared',
  preparedAtUtc: '2026-12-07T15:00:00',
  preparedBy: 'Morgan Ashby',
  mayIssue: true,
  leftOut: 2,
  held: 1,
  entries: 2,
  marking: 'Preliminary',
  notes: ['No entry names a person.'],
  rows: [
    {
      key: 'incident.1',
      recordType: 'Incident',
      recordId: '11111111-1111-1111-1111-111111111111',
      reference: '26-004571',
      treatment: 'Full',
      heldPeople: [],
      unreadable: false,
      printed: {
        kind: 'Incident',
        number: '26-004571',
        when: '12/06/2026 14:00',
        what: 'Shoplifting',
        where: '1200 block of N Main St',
        status: 'Open',
        linkedIncident: null,
      },
    },
    {
      key: 'arrest.2',
      recordType: 'Arrest',
      recordId: '22222222-2222-2222-2222-222222222222',
      reference: 'AR-2026-000004',
      treatment: 'Held',
      heldPeople: [
        { key: 'p1', label: 'Arrestee 1', confirmed: false },
        { key: 'p2', label: 'Witness 1', confirmed: true },
      ],
      unreadable: false,
      printed: {
        kind: 'Arrest',
        number: null,
        when: '12/06/2026',
        what: 'Crime against a person',
        where: null,
        status: null,
        linkedIncident: null,
      },
    },
  ],
};

const statistics: PreparedStatistics = {
  id,
  version: 'v-2',
  fingerprint: 'f',
  status: 'Prepared',
  preparedAtUtc: '2026-12-07T15:00:00',
  preparedBy: 'Morgan Ashby',
  mayIssue: false,
  table: {
    table: 'victims-by-sex',
    title: 'Victims by sex',
    period: 'Year',
    from: '2025-01-01',
    to: '2025-12-31',
    unit: 'Victims',
    rowHeading: 'Sex',
    columns: [{ key: 'count', label: 'Victims' }],
    rows: [
      {
        key: 'F',
        label: 'Female',
        cells: [{ column: 'count', value: null, suppression: 'Small', shown: 'fewer than 5' }],
      },
      {
        key: 'M',
        label: 'Male',
        cells: [{ column: 'count', value: null, suppression: 'Complementary', shown: 'withheld' }],
      },
      { key: 'U', label: 'Unknown', cells: [{ column: 'count', value: 0, suppression: 'None', shown: '0' }] },
    ],
    total: { key: 'total', label: 'Total', cells: [{ column: 'count', value: 41, suppression: 'None', shown: '41' }] },
    marking: '',
    notes: ['Preliminary as of Dec 7, 2026.'],
    counting: 'Victims: each person.',
    minimum: 5,
  },
};

let answer: PreparedOutput;
const prepares: unknown[] = [];
let prepareAnswer: () => Promise<PreparedBlotter>;
const issues: [string, string][] = [];
let issueAnswer: () => Promise<unknown>;
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  preparedQuery: (key: string) => ({
    queryKey: ['public-outputs', 'output', key],
    queryFn: () => Promise.resolve(answer),
  }),
  prepareBlotter: (body: unknown) => {
    prepares.push(body);
    return prepareAnswer();
  },
  issueOutput: (key: string, version: string) => {
    issues.push([key, version]);
    return issueAnswer();
  },
}));

const { PreparedOutputScreen } = await import('./PreparedOutputScreen');

const mount = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <PreparedOutputScreen id={id} />
    </QueryClientProvider>,
  );

beforeEach(() => {
  answer = { kind: 'MediaBlotter', blotter, statistics: null };
  prepares.length = 0;
  issues.length = 0;
  navigate.mockClear();
  prepareAnswer = () => Promise.resolve({ ...blotter, id: 'next' });
  issueAnswer = () =>
    Promise.resolve({
      id: 'i',
      kind: 'MediaBlotter',
      outputNumber: 'PUB-2026-000003',
      sha256: 'ab',
      entries: 2,
      replacesId: 'earlier',
      issuedAtUtc: '2026-12-07T16:00:00',
    });
});

it('shows what each row prints, exactly, and the count left out for the preparer', async () => {
  const { container } = mount();
  const grid = await screen.findByRole('grid', { name: 'What each row prints' });
  const incident = within(grid).getByRole('row', { name: /26-004571/ });
  expect(within(incident).getByText('1200 block of N Main St')).toBeInTheDocument();
  expect(within(incident).getByText('Prints in full')).toBeInTheDocument();
  const arrest = within(grid).getByRole('row', { name: /AR-2026-000004/ });
  expect(within(arrest).getByText('Crime against a person')).toBeInTheDocument();
  expect(within(arrest).getAllByText('Not printed').length).toBe(4);
  expect(screen.getByText(/2 records were left out/)).toBeInTheDocument();
  expect(screen.getByText('Marked on every page: Preliminary')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('decides held rows by preparing again with the decisions', async () => {
  const user = userEvent.setup();
  mount();
  const form = await screen.findByRole('form', { name: 'Decide the held rows' });
  // The confirmation already recorded is kept; the one still open is the preparer's to make.
  expect(within(form).getByRole('checkbox', { name: 'Witness 1: not under the age at the time' })).toBeChecked();
  await user.click(within(form).getByRole('checkbox', { name: 'Arrestee 1: not under the age at the time' }));
  await user.click(within(form).getByRole('button', { name: 'Prepare again with these decisions' }));
  expect(prepares).toEqual([{ date: '2026-12-06', confirmedAges: ['p1', 'p2'], leftOutRows: [] }]);
  expect(navigate).toHaveBeenCalledWith({ to: '/reports/public/prepared/$id', params: { id: 'next' } });
});

it('leaving a row out sends no confirmation for it', async () => {
  const user = userEvent.setup();
  mount();
  const form = await screen.findByRole('form', { name: 'Decide the held rows' });
  await user.click(within(form).getByRole('checkbox', { name: 'Leave this row out' }));
  expect(within(form).getByRole('checkbox', { name: 'Arrestee 1: not under the age at the time' })).toBeDisabled();
  await user.click(within(form).getByRole('button', { name: 'Prepare again with these decisions' }));
  expect(prepares).toEqual([{ date: '2026-12-06', confirmedAges: [], leftOutRows: ['arrest.2'] }]);
});

it('issues only after the question, with the version read', async () => {
  const user = userEvent.setup();
  answer = { kind: 'MediaBlotter', blotter: { ...blotter, held: 0, rows: blotter.rows.slice(0, 1) }, statistics: null };
  mount();
  await user.click(await screen.findByRole('button', { name: 'Issue' }));
  const dialog = await screen.findByRole('alertdialog', { name: 'Issue this output?' });
  expect(issues).toEqual([]);
  await user.click(within(dialog).getByRole('button', { name: 'Issue' }));
  expect(issues).toEqual([[id, 'v-1']]);
  expect(navigate).toHaveBeenCalledWith({
    to: '/reports/public',
    state: {
      reportNotice: expect.stringContaining('Issued as PUB-2026-000003, replacing the earlier issue') as string,
    },
  });
});

it('offers to prepare it again when it changed since it was prepared', async () => {
  const user = userEvent.setup();
  answer = { kind: 'MediaBlotter', blotter: { ...blotter, held: 0, rows: blotter.rows.slice(0, 1) }, statistics: null };
  issueAnswer = () =>
    Promise.reject(
      new ApiProblem(409, { code: 'public-output-changed', detail: 'The records changed since it was prepared.' }),
    );
  mount();
  await user.click(await screen.findByRole('button', { name: 'Issue' }));
  await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Issue' }));
  expect(await screen.findByText('The records changed since it was prepared.')).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Prepare it again' })).toHaveAttribute('href', '/app/reports/public/blotter');
});

it('shows a table’s figures as the server words them, and no Issue where it may not be issued', async () => {
  answer = { kind: 'PublicStatistics', blotter: null, statistics };
  const { container } = mount();
  const table = await screen.findByRole('table', { name: 'Victims by sex' });
  expect(within(table).getByRole('row', { name: /Female/ })).toHaveTextContent('fewer than 5');
  expect(within(table).getByRole('row', { name: /Male/ })).toHaveTextContent('withheld');
  expect(within(table).getByRole('row', { name: /Unknown/ })).toHaveTextContent('0');
  expect(within(table).getByRole('row', { name: /Total/ })).toHaveTextContent('41');
  expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Victims by sex, 2025');
  expect(screen.queryByRole('button', { name: 'Issue' })).toBeNull();
  expect(screen.getByText(/You may not issue it/)).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});
