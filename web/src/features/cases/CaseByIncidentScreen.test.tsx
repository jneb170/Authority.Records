// The case on an incident by its record number: it replaces itself with the case's own route, says when no case is
// open (with Open case for a supervisor once the report is past Draft), and opens one for a role answered { id } only.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import { caseDetail } from './fixtures';

type Nav = { to: string; params: { caseId: string }; replace?: boolean };
const navigate = vi.fn<(nav: Nav) => void>();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
}));
let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../layout/NotFoundScreen', () => ({ NotFoundScreen: () => <h1>Page not found</h1> }));

const notFound = () => new ApiProblem(404, { code: 'not-found', title: 'Not found' });
let incident: object | Error = {};
let found: object | Error = notFound();
let opened: object = {};
const openedOn: string[] = [];
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentByNumberQuery: (n: number) => ({
    queryKey: ['incidents', 'by-number', n],
    queryFn: () => (incident instanceof Error ? Promise.reject(incident) : Promise.resolve(incident)),
  }),
  caseByIncidentQuery: (n: number) => ({
    queryKey: ['cases', 'by-incident', n],
    queryFn: () => (found instanceof Error ? Promise.reject(found) : Promise.resolve(found)),
    retry: false,
  }),
  openCase: (id: string) => {
    openedOn.push(id);
    return Promise.resolve(opened);
  },
}));

const { CaseByIncidentScreen } = await import('./CaseScreen');

function mount(recordNumber = 41) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <CaseByIncidentScreen recordNumber={recordNumber} />
    </QueryClientProvider>,
  );
  return client;
}

const anIncident = (status: string) => ({ id: 'i1', recordNumber: 41, status, details: { incidentNum: '26-004101' } });

beforeEach(() => {
  navigate.mockClear();
  openedOn.length = 0;
  permissions = ['case.read', 'incident.read'];
  incident = anIncident('Open');
  found = notFound();
});

describe('the case on an incident', () => {
  it("replaces itself with the case's own route, with the case already read", async () => {
    found = caseDetail({}, { id: 'c9' });
    const client = mount();
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({ to: '/cases/$caseId', params: { caseId: 'c9' }, replace: true }),
    );
    expect(client.getQueryData(['cases', 'detail', 'c9'])).toMatchObject({ summary: { id: 'c9' } });
  });

  it('is "Page not found" when the incident cannot be seen, never a refusal', async () => {
    incident = notFound();
    mount();
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
  });

  it('says a case opens with the report while the report is a Draft, even to a supervisor', async () => {
    permissions = ['case.read', 'incident.read', 'case.supervise'];
    incident = anIncident('Draft');
    mount();
    expect(await screen.findByRole('heading', { name: 'No case is open on Incident 26-004101' })).toBeInTheDocument();
    expect(screen.getByText('A case opens when the incident report is opened.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Open case/ })).not.toBeInTheDocument();
  });

  it('offers Open case to a supervisor only', async () => {
    mount();
    await screen.findByRole('heading', { name: 'No case is open on Incident 26-004101' });
    expect(screen.getByText('A supervisor can open one for follow-up.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Open case/ })).not.toBeInTheDocument();
  });

  it('opens the case and goes to it, also when the answer carries only its id', async () => {
    permissions = ['case.read', 'incident.read', 'case.supervise'];
    opened = { id: 'c7' };
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Open case' }));
    expect(openedOn).toEqual(['i1']);
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({ to: '/cases/$caseId', params: { caseId: 'c7' }, replace: true }),
    );
  });
});
