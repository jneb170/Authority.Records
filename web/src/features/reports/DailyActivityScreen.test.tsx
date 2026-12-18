// The daily activity report with the router and the API replaced: each section the reader may read, with its rows
// linking to their records, a section they cannot read left out and named, a time not entered read as such, a
// juvenile's arrest marked, the drafts waiting, and a shift run only with both ends.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { DailyActivity, DailyWindow } from './api';
import type { DailySearch } from './dailySearch';
import { setDateTime } from '../../test/dateTime';

const navigate = vi.fn<(nav: { search: DailySearch }) => void>();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['reports.run'] }),
  hasPermission: (u: { permissions: string[] } | null | undefined, p: string) => !!u?.permissions.includes(p),
}));

const report: DailyActivity = {
  date: '2026-11-30',
  from: null,
  to: null,
  asOfUtc: '2026-12-01T12:00:00',
  refreshing: false,
  incidents: [
    {
      incidentId: '11111111-1111-1111-1111-111111111111',
      recordNumber: 10006,
      number: '26-004571',
      approvedAtUtc: '2026-11-30T17:58:00',
      enteredAtUtc: '2026-11-30T16:58:00',
      occurredDate: '2026-11-30',
      occurredAtUtc: null,
      occurredEstimated: false,
      offenses: [],
      address: null,
      owningUnit: null,
      status: 'Open',
      reviewStatus: 'Approved',
    },
  ],
  arrests: [
    {
      arrestId: '22222222-2222-2222-2222-222222222222',
      recordNumber: 10003,
      number: 'AR-2026-000004',
      arrestDate: '2026-11-30',
      arrestedAtUtc: '2026-11-30T20:00:00',
      arrestee: 'Doe, J.',
      mostSeriousCharge: 'Theft',
      status: 'Booked',
      juvenile: true,
    },
  ],
  citations: null,
  cases: [],
  drafts: { notSubmitted: 1, waitingForFirstReview: 2 },
  notIncluded: [{ what: 'Citations', reason: 'needs citation.read' }],
  captions: ['Counts include only the records you may open.'],
  howCounted: [],
};

const asked: DailyWindow[] = [];
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  reportCatalogQuery: {
    queryKey: ['reports', 'catalog'],
    queryFn: () => Promise.resolve({ standard: [], measures: [] }),
  },
  dailyActivityQuery: (window: DailyWindow) => ({
    queryKey: ['reports', 'daily-activity', window],
    queryFn: () => {
      asked.push(window);
      return Promise.resolve(report);
    },
  }),
}));

const { DailyActivityScreen } = await import('./DailyActivityScreen');

function mount(search: DailySearch = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <DailyActivityScreen search={search} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  asked.length = 0;
  navigate.mockClear();
});

it('shows the sections the reader may read, and names the one left out', async () => {
  const { container } = mount();
  const incidents = await screen.findByRole('grid', { name: 'Incidents approved' });
  expect(within(incidents).getByText('No Group A offense')).toBeInTheDocument();
  expect(within(incidents).getByText('Nov 30, 2026, time not entered')).toBeInTheDocument();
  const arrests = screen.getByRole('grid', { name: 'Arrests made' });
  expect(within(arrests).getByText('Juvenile')).toBeInTheDocument();
  expect(screen.queryByRole('grid', { name: 'Citations issued' })).toBeNull();
  expect(screen.getByText('Citations: needs citation.read')).toBeInTheDocument();
  expect(screen.getByText(/1 draft report not yet submitted/)).toBeInTheDocument();
  expect(asked).toEqual([{}]);
  expect((await axe(container)).violations).toEqual([]);
});

it('runs a shift only with both ends', async () => {
  const user = userEvent.setup();
  mount({ date: '2026-11-29' });
  await screen.findByRole('grid', { name: 'Incidents approved' });
  expect(asked).toEqual([{ date: '2026-11-29' }]);
  await user.click(screen.getByRole('button', { name: /For/ }));
  await user.click(await screen.findByRole('option', { name: /A shift/ }));
  await user.click(screen.getByRole('button', { name: 'Run report' }));
  expect(navigate).not.toHaveBeenCalled();
  expect(screen.getByText('Enter when the shift starts.')).toBeInTheDocument();
});

it('runs a shift typed on the 24-hour clock, and not one whose end has no time', async () => {
  const user = userEvent.setup();
  mount({ date: '2026-11-29' });
  await screen.findByRole('grid', { name: 'Incidents approved' });
  await user.click(screen.getByRole('button', { name: /For/ }));
  await user.click(await screen.findByRole('option', { name: /A shift/ }));
  setDateTime('From', '2026-11-29T0600');
  setDateTime('To', '2026-11-29T');
  await user.click(screen.getByRole('button', { name: 'Run report' }));
  expect(navigate).not.toHaveBeenCalled();
  expect(screen.getByText('Enter when the shift ends.')).toBeInTheDocument();
  setDateTime('To', '2026-11-29T6p');
  await user.click(screen.getByRole('button', { name: 'Run report' }));
  expect(navigate).toHaveBeenCalledWith(
    expect.objectContaining({ search: { from: '2026-11-29T06:00', to: '2026-11-29T18:00' } }),
  );
});
