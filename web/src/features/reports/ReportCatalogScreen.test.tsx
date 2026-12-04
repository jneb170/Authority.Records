// The reports catalog with the API replaced: each standard report the reader may run, with its question, the daily
// activity report on its own route, the way to the analytics page, an empty catalog said as such, a refusal shown, and
// the custom reports: Mine, Shared with me and, for an administrator, the agency's others, each only where it has
// entries, and the builder and the code groups only for reports.build.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';

const navigate = vi.fn(() => Promise.resolve());
let routerState: Record<string, unknown> = {};
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: { key?: string; id?: string } }) => (
    <a href={`/app${to.replace('$key', params?.key ?? '').replace('$id', params?.id ?? '')}`}>{children}</a>
  ),
  useNavigate: () => navigate,
  useRouterState: ({ select }: { select: (s: { location: { state: Record<string, unknown> } }) => unknown }) =>
    select({ location: { state: routerState } }),
}));
let permissions = ['reports.run'];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] } | null | undefined, p: string) => !!u?.permissions.includes(p),
}));

let answer: () => Promise<unknown>;
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  reportCatalogQuery: { queryKey: ['reports', 'catalog'], queryFn: () => answer() },
}));

const summary = (id: string, name: string, over: object = {}) => ({
  id,
  name,
  description: null,
  source: 'arrest-charges',
  output: 'BarChart',
  ownerUserId: 'me',
  isMine: true,
  sharing: 'Private',
  lastChangedUtc: '2026-12-01T10:00:00',
  version: 'v1',
  ...over,
});
let savedAnswer: () => Promise<unknown>;
vi.mock('./builder/api', async (original) => ({
  ...(await original<typeof import('./builder/api')>()),
  savedReportsQuery: { queryKey: ['reports', 'saved'], queryFn: () => savedAnswer() },
}));

const { ReportCatalogScreen } = await import('./ReportCatalogScreen');

const mount = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ReportCatalogScreen />
    </QueryClientProvider>,
  );

beforeEach(() => {
  permissions = ['reports.run'];
  routerState = {};
  savedAnswer = () => Promise.resolve({ mine: [], sharedWithMe: [], others: [] });
  answer = () =>
    Promise.resolve({
      sources: [],
      measures: [],
      standard: [
        {
          key: 'daily-activity',
          route: 'daily-activity',
          title: 'Daily activity',
          question: 'What happened yesterday?',
        },
        { key: 'clearance', route: 'standard', title: 'Clearance rates', question: 'What share do we clear?' },
      ],
    });
});

it('lists the reports the reader may run, each with its question, and the analytics page', async () => {
  const { container } = mount();
  expect(await screen.findByRole('link', { name: 'Clearance rates' })).toHaveAttribute(
    'href',
    '/app/reports/standard/clearance',
  );
  expect(screen.getByText('What share do we clear?')).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Daily activity' })).toHaveAttribute('href', '/app/reports/daily-activity');
  expect(screen.getByRole('link', { name: /Analytics/ })).toHaveAttribute('href', '/app/analytics');
  expect((await axe(container)).violations).toEqual([]);
});

it('says so when there is no report of records the reader may open', async () => {
  answer = () => Promise.resolve({ sources: [], measures: [], standard: [] });
  mount();
  expect(await screen.findByText('There are no reports of records you may open.')).toBeInTheDocument();
});

it('shows a refusal as the server words it', async () => {
  answer = () =>
    Promise.reject(
      new ApiProblem(403, { code: 'module-switched-off', detail: 'Reports is switched off for this agency.' }),
    );
  mount();
  expect(await screen.findByText('Reports is switched off for this agency.')).toBeInTheDocument();
});

it('lists the custom reports by group, each with its source, output, sharing and change', async () => {
  savedAnswer = () =>
    Promise.resolve({
      mine: [summary('r1', 'Charges by level', { sharing: 'Agency' })],
      sharedWithMe: [summary('r2', 'Burglaries by ZIP', { isMine: false, ownerUserId: 'other', sharing: 'Units' })],
      others: [],
    });
  const { container } = mount();
  expect(await screen.findByRole('link', { name: 'Charges by level' })).toHaveAttribute(
    'href',
    '/app/reports/saved/r1',
  );
  expect(screen.getByRole('heading', { name: 'Mine (1)' })).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Shared with me (1)' })).toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: /other custom reports/ })).toBeNull();
  expect(screen.getByText(/Arrest charges · Bar chart, with its table · Shared with the agency/)).toBeInTheDocument();
  expect(screen.getByText(/Shared with units · another user/)).toBeInTheDocument();
  // Building needs reports.build.
  expect(screen.queryByRole('link', { name: 'New custom report' })).toBeNull();
  expect((await axe(container)).violations).toEqual([]);
});

it('offers the builder and the code groups to reports.build, and says a deletion once', async () => {
  permissions = ['reports.run', 'reports.build'];
  routerState = { reportNotice: '"Old report" was deleted.' };
  mount();
  expect(await screen.findByRole('link', { name: 'New custom report' })).toHaveAttribute(
    'href',
    '/app/reports/builder',
  );
  expect(screen.getByRole('link', { name: 'Code groups' })).toHaveAttribute('href', '/app/reports/code-groups');
  expect(screen.getByText('"Old report" was deleted.')).toBeInTheDocument();
  expect(navigate).toHaveBeenCalledWith(expect.objectContaining({ state: {}, replace: true }));
});
