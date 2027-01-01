// A report started from a call (roadmap 1G.0, D12): the call's number and time are filled in, the call shows beside the
// form, the create goes to the call's own route, and the time dispatch received it is left to the server when untouched.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { aCall } from '../calls/testCall';

const navigate = vi.fn(() => Promise.resolve());
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
  useNavigate: () => navigate,
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: () => true,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      ambiguousLocalTime: 'Ask',
      nonexistentLocalTime: 'Reject',
      state: 'TX',
      hotkeys: { save: 'Alt+S' },
    },
  }),
}));

const { ApiProblem } = await import('../../api/problems');
const call = aCall();
let callFails = false;
const created = vi.fn();
const saved = vi.fn();
const place = { id: 'p1', streetLine: '100 Main St', city: 'Plano', zip: '75074', recordNumber: 12 };
const draft = {
  id: 'i1',
  version: 'v1',
  details: { incidentNum: '2026-1', cfsNum: call.callNumber },
  reportedOn: null,
};
const answer = (data: unknown) => Promise.resolve({ data });
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string) => {
      if (path === '/api/v1/calls/{id}')
        return callFails ? Promise.reject(new ApiProblem(404, { code: 'not-found' })) : answer(call);
      return answer(path === '/api/v1/locations/{id}' ? place : []);
    },
    POST: (path: string, init: { body: unknown }) => {
      if (path === '/api/v1/locations/search') return answer({ items: [place] });
      if (path.includes('possible-duplicates')) return answer([]);
      created(path, init.body);
      return answer(draft);
    },
    PUT: (_path: string, init: { body: unknown }) => {
      saved(init.body);
      return answer(draft);
    },
  },
}));
const { IncidentCreateScreen } = await import('./IncidentCreateScreen');

const mount = (callId?: string) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <IncidentCreateScreen callId={callId} />
    </QueryClientProvider>,
  );

beforeEach(() => {
  callFails = false;
  vi.clearAllMocks();
});

it('starts from the call and creates through the call’s own route', async () => {
  const { container } = mount(call.id);
  const user = userEvent.setup();
  expect(await screen.findByRole('textbox', { name: 'CFS number' })).toHaveValue('26-1001');
  const beside = screen.getByRole('complementary', { name: 'Call 26-1001' });
  expect(beside).toHaveTextContent('BURGLARY');
  await user.click(await screen.findByRole('button', { name: 'Use this place: 100 Main St' }));
  await waitFor(() => expect(within(beside).getByText('In the report')).toHaveFocus());
  expect((await axe(container)).violations).toEqual([]);

  await user.click(screen.getByRole('button', { name: /Create report/ }));
  await waitFor(() => expect(navigate).toHaveBeenCalled());
  expect(created).toHaveBeenCalledExactlyOnceWith(
    '/api/v1/calls/{id}/reports',
    expect.objectContaining({ cfsNum: '26-1001', reportedOn: null }),
  );
  expect(saved).toHaveBeenCalledWith(expect.objectContaining({ locationId: 'p1' }));
});

it('creates a report of no call as before', async () => {
  mount();
  await userEvent.click(await screen.findByRole('button', { name: /Create report/ }));
  await waitFor(() => expect(created).toHaveBeenCalled());
  expect(created.mock.lastCall?.[0]).toBe('/api/v1/incidents');
  expect(screen.queryByRole('complementary')).toBeNull();
});

it('warns before creating without what was typed in the location box', async () => {
  mount();
  const user = userEvent.setup();
  await user.type(await screen.findByRole('combobox', { name: /^Location/ }), '100 Main');
  await user.keyboard('{Escape}');
  await user.tab();
  await user.click(screen.getByRole('button', { name: /Create report/ }));
  expect(await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' })).toHaveTextContent('“Location”');
  expect(created).not.toHaveBeenCalled();
  await user.click(screen.getByRole('button', { name: 'Create without it' }));
  await waitFor(() => expect(created).toHaveBeenCalled());
});

it('warns before creating without what was typed in the charge box', async () => {
  mount();
  const user = userEvent.setup();
  await user.type(await screen.findByRole('combobox', { name: 'Add an offense' }), 'x');
  await user.tab();
  await user.click(screen.getByRole('button', { name: /Create report/ }));
  expect(await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' })).toHaveTextContent(
    '“Add an offense”',
  );
  expect(created).not.toHaveBeenCalled();
});

it('does not warn once the call’s place is used instead of what was typed', async () => {
  mount(call.id);
  const user = userEvent.setup();
  await user.type(await screen.findByRole('combobox', { name: /^Location/ }), '100 Main');
  await user.keyboard('{Escape}');
  await user.tab();
  await user.click(await screen.findByRole('button', { name: 'Use this place: 100 Main St' }));
  await user.click(screen.getByRole('button', { name: /Create report/ }));
  await waitFor(() => expect(created).toHaveBeenCalled());
  expect(screen.queryByRole('alertdialog')).toBeNull();
});

it('offers to start without a call it cannot read', async () => {
  callFails = true;
  mount(call.id);
  expect(await screen.findByRole('link', { name: 'Start a report without the call' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Create report/ })).toBeNull();
});
