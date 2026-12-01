// The case card on the incident screen: withheld without case.read, the case's facts, Open case, the screening line.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import { caseDetail } from './fixtures';

const navigate = vi.fn();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useNavigate: () => navigate,
}));
let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

let found: object | Error = {};
const asked = vi.fn();
const opened: string[] = [];
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  caseByIncidentQuery: (n: number) => ({
    queryKey: ['cases', 'by-incident', n],
    queryFn: () => {
      asked(n);
      return found instanceof Error ? Promise.reject(found) : Promise.resolve(found);
    },
    retry: false,
  }),
  openCase: (id: string) => {
    opened.push(id);
    return Promise.resolve({ id: 'c9' });
  },
}));

const { IncidentCaseCard } = await import('./IncidentCaseCard');
const notFound = () => new ApiProblem(404, { code: 'not-found', title: 'Not found' });

function mount(status = 'Open') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <IncidentCaseCard incident={{ id: 'i1', recordNumber: 41, status }} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  permissions = ['case.read'];
  found = caseDetail();
  navigate.mockReset();
  asked.mockReset();
  opened.length = 0;
});

it('is withheld without case.read, and asks for nothing', () => {
  permissions = ['incident.read'];
  const { container } = mount();
  expect(container).toBeEmptyDOMElement();
  expect(asked).not.toHaveBeenCalled();
});

it('shows status, investigator, the next due task and a link to the case', async () => {
  found = caseDetail(
    {},
    {
      status: 'Active',
      primaryInvestigatorName: 'Dana Reyes',
      openTaskCount: 2,
      nextTaskDueOn: '2026-12-03',
      hasOverdueTask: false,
      awaitingScreening: false,
      solvabilityFactors: ['WitnessAvailable'],
    },
  );
  const { container } = mount();
  expect(await screen.findByText('Dana Reyes')).toBeInTheDocument();
  expect(screen.getByText('Active')).toBeInTheDocument();
  expect(screen.getByText(/Task due Dec 3, 2026/)).toBeInTheDocument();
  expect(screen.getByText(/1 of \d+ solvability factors present/)).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Open case file' })).toHaveAttribute('href', '/cases/$caseId');
  expect((await axe(container)).violations).toEqual([]);
});

it('says unassigned and waiting to be screened', async () => {
  found = caseDetail({}, { awaitingScreening: true });
  mount();
  expect(await screen.findAllByText('Unassigned')).toHaveLength(2);
  expect(screen.getByText('Waiting to be screened for follow-up.')).toBeInTheDocument();
  expect(screen.getByText('Nothing due')).toBeInTheDocument();
});

it('offers Open case to a supervisor when there is none, and goes to the case it opens', async () => {
  permissions = ['case.read', 'case.supervise'];
  found = notFound();
  mount();
  await userEvent.click(await screen.findByRole('button', { name: 'Open case' }));
  await waitFor(() => expect(navigate).toHaveBeenCalledWith({ to: '/cases/$caseId', params: { caseId: 'c9' } }));
  expect(opened).toEqual(['i1']);
});

it('offers no Open case without case.supervise, or on a Draft', async () => {
  found = notFound();
  const { unmount } = mount();
  expect(await screen.findByText(/A supervisor can open one/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Open case' })).toBeNull();
  unmount();
  permissions = ['case.read', 'case.supervise'];
  mount('Draft');
  expect(await screen.findByText(/No case yet/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Open case' })).toBeNull();
});
