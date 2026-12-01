// The reports catalog with the API replaced: each standard report the reader may run, with its question, the daily
// activity report on its own route, the way to the analytics page, an empty catalog said as such, and a refusal shown.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: { key?: string } }) => (
    <a href={`/app${to.replace('$key', params?.key ?? '')}`}>{children}</a>
  ),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['reports.run'] }),
  hasPermission: (u: { permissions: string[] } | null | undefined, p: string) => !!u?.permissions.includes(p),
}));

let answer: () => Promise<unknown>;
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  reportCatalogQuery: { queryKey: ['reports', 'catalog'], queryFn: () => answer() },
}));

const { ReportCatalogScreen } = await import('./ReportCatalogScreen');

const mount = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ReportCatalogScreen />
    </QueryClientProvider>,
  );

beforeEach(() => {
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
