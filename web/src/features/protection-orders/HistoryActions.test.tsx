// Adding to an order's history: which actions a role is offered, what each sends, and what the screen checks first.
// The API and the session are replaced; the server's own rules are tested in ProtectionOrderFlowTests and the API tests.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { ProtectionOrderOptions } from './api';

const user = { userId: 'me', permissions: [] as string[] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
const calls = {
  service: vi.fn(),
  modification: vi.fn(),
  expiry: vi.fn(),
  custody: vi.fn(),
  termination: vi.fn(),
  related: vi.fn(),
  unlinkRelated: vi.fn(),
  links: vi.fn(),
  withdraw: vi.fn(),
};
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  historyCalls: calls,
}));

const { HistoryActions } = await import('./HistoryActions');
const { anOrder } = await import('./testOrder');

const options: ProtectionOrderOptions = {
  types: [],
  conditions: [],
  relationships: [],
  serviceMethods: [{ id: 'm1', label: 'In person', ncicCode: null, value: 'InPerson' }],
  expiringSoonDays: 14,
};

function show(permissions: string[], order = anOrder()) {
  user.permissions = permissions;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <HistoryActions order={order} options={options} timeZoneId="America/Chicago" />
    </QueryClientProvider>,
  );
}

beforeEach(() => Object.values(calls).forEach((c) => c.mockReset().mockResolvedValue({ id: 'new' })));

describe('adding to the history', () => {
  it('offers an officer service only, a reader nothing, and links only to a reader of incidents and arrests', () => {
    const { unmount } = show(['protection-order.read', 'protection-order.serve']);
    expect(screen.getByRole('button', { name: 'Record service' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Record a modification' })).toBeNull();
    unmount();

    const reader = show(['protection-order.read']);
    expect(screen.queryByRole('heading', { name: 'Add to the history' })).toBeNull();
    reader.unmount();

    show(['protection-order.read', 'protection-order.write', 'incident.read']);
    expect(screen.getByRole('button', { name: 'Record a modification' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Withdraw an entry' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Link an incident or arrest' })).toBeNull();
  });

  it('records service by the user on the agency’s today, and says so', async () => {
    const view = show(['protection-order.read', 'protection-order.serve']);
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: 'Record service' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record service' });
    expect((await axe(view.baseElement)).violations).toEqual([]);
    await u.type(screen.getByRole('textbox', { name: 'At (24-hour, HH:MM)' }), '14:05');
    await u.type(screen.getByRole('textbox', { name: /^Where/ }), 'County jail lobby');
    await u.click(screen.getAllByRole('button', { name: 'Record service' }).at(-1) as HTMLElement);

    await waitFor(() => expect(calls.service).toHaveBeenCalledTimes(1));
    const [id, entry] = calls.service.mock.calls[0] as [string, Record<string, unknown>];
    expect(id).toBe('o1');
    expect(entry).toMatchObject({
      outcome: 'Served',
      servedAtTime: '14:05:00',
      servedByUserId: 'me',
      servedByText: null,
      place: 'County jail lobby',
      modificationId: null,
    });
    expect(entry.servedOn).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    expect(await screen.findByText('Service recorded.')).toBeInTheDocument();
    expect(dialog).not.toBeInTheDocument();
  });

  it('asks for what is missing before sending anything', async () => {
    show(['protection-order.read', 'protection-order.serve']);
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: 'Record service' }));
    await screen.findByRole('dialog', { name: 'Record service' });
    await u.type(screen.getByRole('textbox', { name: 'At (24-hour, HH:MM)' }), '25:00');
    await u.click(screen.getByRole('checkbox', { name: /I served it/ }));
    await u.click(screen.getAllByRole('button', { name: 'Record service' }).at(-1) as HTMLElement);
    expect(await screen.findByText('Enter a time as HH:MM, 24-hour.')).toBeInTheDocument();
    expect(screen.getByText('Say who served it, or tick "I served it".')).toBeInTheDocument();
    expect(calls.service).not.toHaveBeenCalled();
  });

  it('withdraws an entry with the reason given', async () => {
    show(['protection-order.read', 'protection-order.write']);
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: 'Withdraw an entry' }));
    await screen.findByRole('dialog', { name: 'Withdraw an entry' });
    await u.click(screen.getByRole('button', { name: /^Choose the entry/ }));
    await u.click(await screen.findByRole('option', { name: /^Service, 2026-11-20/ }));
    await u.type(screen.getByRole('textbox', { name: /^Why it is withdrawn/ }), 'Entered on the wrong order');
    await u.click(screen.getAllByRole('button', { name: 'Withdraw an entry' }).at(-1) as HTMLElement);
    await waitFor(() =>
      expect(calls.withdraw).toHaveBeenCalledWith('o1', 'service', 's1', 'Entered on the wrong order'),
    );
    expect(await screen.findByText('Entry withdrawn.')).toBeInTheDocument();
  });

  it('refuses a record number too long to look up exactly, before reading anything', async () => {
    show(['protection-order.read', 'protection-order.write']);
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: 'Link a related order' }));
    await screen.findByRole('dialog', { name: 'Link a related order' });
    // The field holds 15 digits; a pasted 16th is cut off, and 15 are always exact.
    await u.type(screen.getByRole('textbox', { name: /^The other protection order #/ }), '1234567890123456');
    expect(screen.getByRole('textbox', { name: /^The other protection order #/ })).toHaveValue('123456789012345');
    await u.clear(screen.getByRole('textbox', { name: /^The other protection order #/ }));
    await u.type(screen.getByRole('textbox', { name: /^The other protection order #/ }), '12a');
    await u.click(screen.getAllByRole('button', { name: 'Link a related order' }).at(-1) as HTMLElement);
    expect(await screen.findByText('Enter a record number.')).toBeInTheDocument();
    expect(calls.related).not.toHaveBeenCalled();
  });
});
