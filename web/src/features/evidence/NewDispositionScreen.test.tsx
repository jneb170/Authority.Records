// The disposition queue and the form that makes a request, with the session, the router and the HTTP client replaced: the tabs and what
// each asks the server for, who is offered a new request, and what each kind sends.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { dispositionsWithDefaults } from './dispositionSearch';
import { aRequestRow, settings } from './testEvidence';

const navigate = vi.fn();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
  useBlocker: () => ({ status: 'idle' }),
}));
const session = { userId: 'tech', permissions: [] as string[] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => session,
  hasPermission: (u: typeof session, p: string) => u.permissions.includes(p),
}));
const agency = { ...settings };
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: agency, error: null }) }));

interface Sent {
  method: string;
  path: string;
  init: { body?: unknown; params?: { query?: Record<string, unknown> } };
}
const answers = new Map<string, unknown>();
const sent: Sent[] = [];
const reply = (method: string) => (path: string, init: Sent['init']) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  if (answer instanceof Error) return Promise.reject(answer);
  return Promise.resolve({ data: answer, response: new Response(null, { status: 200 }) });
};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));

const { ApiProblem } = await import('../../api/problems');
const { DispositionsScreen } = await import('./DispositionsScreen');
const { NewDispositionScreen } = await import('./NewDispositionScreen');

const show = (screenShown: ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {screenShown}
    </QueryClientProvider>,
  );
const choose = async (u: ReturnType<typeof userEvent.setup>, label: RegExp, option: string) => {
  await u.click(screen.getByRole('button', { name: label }));
  await u.click(await screen.findByRole('option', { name: option }));
};

const requests = '/api/v1/evidence-dispositions';
const made = () => sent.filter((s) => s.path === requests && s.method === 'POST').map((s) => s.init.body);
const blank = {
  partyCode: null,
  partyReference: null,
  destructionMethodCode: null,
  reviewOn: null,
  recipientNameId: null,
  courtOrderId: null,
  orderDirectsDisposition: false,
  orderCourt: null,
  orderNumber: null,
  orderCondition: null,
  state: null,
};

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  navigate.mockReset();
  agency.evidenceTakesStateTerms = false;
  session.permissions = ['evidence.read', 'evidence.custody', 'picklist.read'];
  answers.set(`GET ${requests}`, { items: [aRequestRow()], pageNumber: 1, pageSize: 50, totalCount: 1 });
  answers.set('GET /api/v1/picklists/{type}', [{ id: 'm', value: 'Incineration', label: 'Incineration' }]);
});

describe('DispositionsScreen', () => {
  it('lists the requests by where they stand, and keeps the tab in the URL', async () => {
    const u = userEvent.setup();
    const { container } = show(<DispositionsScreen params={dispositionsWithDefaults({})} />);
    const table = await screen.findByRole('grid', { name: 'Disposition requests' });
    expect(await within(table).findByText('Request 90001')).toBeInTheDocument();
    expect(within(table).getByText('Destroy')).toBeInTheDocument();
    expect(within(table).getByText('Waiting for approval')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'New request' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    await u.click(screen.getByRole('tab', { name: 'My sign-offs' }));
    const search = (navigate.mock.calls.at(-1)?.[0] as { search: (p: object) => object }).search;
    expect(search({ page: 3 })).toEqual({ tab: 'mine', page: undefined });
  });

  it('asks for those that wait for the user’s own sign-off, or by status, and offers a reader no new request', async () => {
    session.permissions = ['evidence.read'];
    const { unmount } = show(<DispositionsScreen params={dispositionsWithDefaults({ tab: 'mine' })} />);
    await screen.findByText('Request 90001');
    expect(screen.queryByRole('link', { name: 'New request' })).not.toBeInTheDocument();
    expect(sent.at(-1)?.init.params?.query).toMatchObject({ AwaitingMySignOff: true, Status: undefined });
    unmount();
    show(<DispositionsScreen params={dispositionsWithDefaults({ tab: 'Approved', kind: 'Sale' })} />);
    await screen.findByText('Request 90001');
    expect(sent.at(-1)?.init.params?.query).toMatchObject({
      Status: 'Approved',
      Kind: 'Sale',
      AwaitingMySignOff: undefined,
      Sort: 'requested',
      Descending: true,
    });
  });
});

describe('NewDispositionScreen', () => {
  it('asks to destroy the items scanned, and goes to the request', async () => {
    const u = userEvent.setup();
    answers.set(`POST ${requests}`, { id: 'd9', recordNumber: 90009 });
    const { container } = show(<NewDispositionScreen tag="e26-00042" />);
    await u.click(await screen.findByRole('button', { name: 'Send the request' }));
    expect(screen.getAllByText('Choose what should become of the items.').length).toBeGreaterThan(0);
    await u.type(screen.getByRole('textbox', { name: /^Tags/ }), 'e26-00043{Enter}e26-00044{Enter}');
    await u.click(screen.getByRole('button', { name: 'Take out E26-00044' }));
    await choose(u, /What should become of it/, 'Destroy');
    await choose(u, /How it is destroyed/, 'Incineration');
    await u.type(screen.getByRole('textbox', { name: /^Reason/ }), 'The case is over');
    // The law's fields show only where the agency's state asks for any.
    expect(screen.queryByText('What your state’s law asks for')).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    await u.click(screen.getByRole('button', { name: 'Send the request' }));
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({
        to: '/evidence/dispositions/$dispositionId',
        params: { dispositionId: 'd9' },
      }),
    );
    expect(made()).toEqual([
      {
        kind: 'Destroy',
        tags: ['E26-00042', 'E26-00043'],
        itemIds: null,
        terms: { ...blank, reason: 'The case is over', destructionMethodCode: 'Incineration' },
      },
    ]);
  });

  it('says whom a return goes back to before it is sent, and never sends one without', async () => {
    const u = userEvent.setup();
    answers.set('POST /api/v1/names/search', {
      items: [{ id: 'n1', recordNumber: 12, lastOrBusinessName: 'Doe', firstName: 'Jane' }],
    });
    answers.set(`POST ${requests}`, { id: 'd9', recordNumber: 90009 });
    show(<NewDispositionScreen tag="E26-00042" />);
    await screen.findByRole('button', { name: 'Send the request' });
    await choose(u, /What should become of it/, 'Return to its owner');
    await u.type(screen.getByRole('textbox', { name: /^Reason/ }), 'The owner asked for it');
    await u.click(screen.getByRole('button', { name: 'Send the request' }));
    expect(screen.getAllByText('Say who the items go back to.').length).toBeGreaterThan(0);
    expect(made()).toEqual([]);
    const recipient = screen.getByRole('combobox', { name: /Who it goes back to/ });
    expect(recipient).toHaveAttribute('autocapitalize', 'words');
    await u.type(recipient, 'Doe');
    await u.click(await screen.findByRole('option', { name: /Doe, Jane/ }));
    expect(screen.getByText('Doe, Jane (#12)')).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Send the request' }));
    await waitFor(() => expect(made()).toHaveLength(1));
    expect(made()[0]).toMatchObject({
      kind: 'ReturnToOwner',
      terms: { recipientNameId: 'n1', destructionMethodCode: null },
    });
  });

  it('asks again whether the order directs this when another order, or another kind, is chosen', async () => {
    const u = userEvent.setup();
    session.permissions = [...session.permissions, 'court-order.read'];
    const anOrder = (id: string, number: string) => ({ id, number, kindLabel: 'Release', statusLabel: 'Active' });
    answers.set('GET /api/v1/court-orders', { items: [anOrder('o1', '296-1'), anOrder('o2', '296-2')] });
    show(<NewDispositionScreen tag="E26-00042" />);
    await screen.findByRole('button', { name: 'Send the request' });
    await choose(u, /What should become of it/, 'Destroy');
    await choose(u, /Order of the register/, '296-1, Release (active)');
    await u.click(screen.getByRole('radio', { name: 'Yes' }));
    expect(screen.getByRole('radio', { name: 'Yes' })).toBeChecked();
    await choose(u, /Order of the register/, '296-2, Release (active)');
    expect(screen.getByRole('radio', { name: 'Yes' })).not.toBeChecked();
    // Nor does an order that directs one thing direct another.
    await u.click(screen.getByRole('radio', { name: 'Yes' }));
    await choose(u, /What should become of it/, 'Return to its owner');
    expect(screen.getByRole('radio', { name: 'Yes' })).not.toBeChecked();
  });

  it('asks for what the state’s law asks only where it asks, and shows each item refused with why', async () => {
    const u = userEvent.setup();
    agency.evidenceTakesStateTerms = true;
    answers.set(
      `POST ${requests}`,
      new ApiProblem(422, {
        code: 'evidence.batch.refused',
        detail: 'Nothing was recorded.',
        refusals: [{ item: 'E26-00042', code: 'evidence.state', message: 'It is already on another request.' }],
      } as never),
    );
    show(<NewDispositionScreen tag="E26-00042" />);
    await screen.findByRole('button', { name: 'Send the request' });
    await choose(u, /What should become of it/, 'Sell');
    expect(screen.getByText('What your state’s law asks for')).toBeInTheDocument();
    await choose(u, /How the owner was told/, 'By certified mail');
    await u.type(screen.getByLabelText(/Day the owner was told/), '2026-08-01');
    await u.type(screen.getByRole('textbox', { name: /Fair market value/ }), '$1,250.50');
    await u.type(screen.getByRole('textbox', { name: /^Reason/ }), 'Nobody claimed it');
    await u.click(screen.getByRole('button', { name: 'Send the request' }));
    expect(await screen.findByText(/It is already on another request/)).toHaveTextContent('E26-00042');
    expect(made()[0]).toMatchObject({
      kind: 'Sale',
      terms: { state: { ownerNotice: 'CertifiedMail', ownerNoticeOn: '2026-08-01', fairMarketValue: 1250.5 } },
    });
    expect(navigate).not.toHaveBeenCalled();
  });
});
