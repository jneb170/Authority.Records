// Correcting an order on its page, with the record lock replaced by one the test drives (as NameEditor.test.tsx):
// Modify, Save with the version the edit began from, a save someone else's correction refused, and no Modify for a
// reader who may not write. The router, the session and the API are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { LockMode } from '../../locks/useRecordLock';
import type { ProtectionOrder, ProtectionOrderOptions } from './api';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'Alt+M', save: 'Alt+S', release: 'Alt+R' },
};
const writer = ['protection-order.read', 'protection-order.write', 'name.read', 'records.read'];
const user = { userId: 'me', permissions: writer };
let record: ProtectionOrder;
const options: ProtectionOrderOptions = {
  types: [{ id: 't1', label: 'Magistrate’s order for emergency protection', ncicCode: null, value: 't1' }],
  conditions: [{ id: 'c1', label: 'No contact with the protected person', ncicCode: '01', value: 'c1' }],
  relationships: [],
  serviceMethods: [],
  expiringSoonDays: 14,
};

const saveProtectionOrder = vi.fn();
const saveProtectionOrderConfidential = vi.fn();
// Each read of the confidential details (each one an entry in the access audit).
const readConfidential = vi.fn();
const stopEditing = vi.fn();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/protection-orders">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
  useNavigate: () => vi.fn(),
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../../locks/useRecordLock', async () => {
  const { useState } = await import('react');
  return {
    useRecordLock: () => {
      const [mode, setMode] = useState<LockMode>('view');
      return {
        mode,
        takenOver: undefined,
        takeOver: () => Promise.resolve('acquired'),
        waitForNewestRead: () => Promise.resolve(),
        secondsLeft: 600,
        expiring: false,
        problem: undefined,
        startEditing: () => {
          setMode('editing');
          return Promise.resolve(true);
        },
        stopEditing: () => {
          stopEditing();
          setMode('view');
          return Promise.resolve();
        },
        noteActivity: () => {},
        keepEditing: () => Promise.resolve(),
        markReleased: () => setMode('view'),
      };
    },
  };
});
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  protectionOrderQuery: (id: string) => ({
    queryKey: ['protection-orders', 'detail', id],
    queryFn: () => Promise.resolve(record),
  }),
  protectionOrderOptionsQuery: () => ({
    queryKey: ['protection-orders', 'options'],
    queryFn: () => Promise.resolve(options),
  }),
  saveProtectionOrder: (...args: unknown[]) => saveProtectionOrder(...args) as unknown,
  protectionOrderConfidentialQuery: (id: string) => ({
    queryKey: ['protection-order-confidential', id],
    queryFn: () => readConfidential() as unknown,
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
  }),
  saveProtectionOrderConfidential: (...args: unknown[]) => saveProtectionOrderConfidential(...args) as unknown,
}));
vi.mock('../locations/api', () => ({
  displayNamesQuery: () => ({ queryKey: ['users'], queryFn: () => Promise.resolve({}) }),
}));

const { ProtectionOrderScreen } = await import('./ProtectionOrderScreen');
const { anOrder } = await import('./testOrder');

async function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <ProtectionOrderScreen id="o1" />
    </QueryClientProvider>,
  );
  await screen.findByRole('heading', { level: 1, name: 'Protection order #1042' });
  return view;
}

const judge = () => screen.getByRole('textbox', { name: 'Judge or magistrate' });
const phone = () => screen.getByRole('textbox', { name: 'Phone' });

const confidential = {
  protectionOrderId: 'o1',
  contacts: [
    {
      partyId: 'p2',
      address: {
        street: '9 Hidden Way',
        city: 'Springfield',
        state: 'TX',
        zip: '75002',
        county: null,
        countyCode: null,
        isEmpty: false,
      },
      phone: '555-0100',
      workplaceName: null,
      workplaceAddress: null,
      childCareOrSchool: null,
    },
  ],
  places: [{ placeId: 'pl1', description: 'Her office, 4th floor' }],
  advisories: [],
  restrainedAddress: null,
  servicePlaces: [],
};
const holder = [...writer, 'protection-order.confidential'];
const place = {
  id: 'pl1',
  kind: 'WorkplaceOrBusiness',
  minimumDistance: 200,
  distanceUnit: 'Feet',
  descriptionOmittedByCourt: false,
  hasDescription: true,
} satisfies ProtectionOrder['places'][number];

beforeEach(() => {
  record = anOrder({
    conditions: [
      {
        conditionId: 'c1',
        label: 'No contact',
        value: null,
        ncicCode: '01',
        appliesTo: 'RestrainedPerson',
        details: null,
      },
    ],
  });
  saveProtectionOrder.mockReset();
  saveProtectionOrderConfidential.mockReset();
  readConfidential.mockReset();
  readConfidential.mockResolvedValue(confidential);
  stopEditing.mockReset();
  user.permissions = writer;
});

describe('correcting an order', () => {
  it('saves every field with the version the edit began from, keeps a withheld address unsent, and says so', async () => {
    saveProtectionOrder.mockResolvedValue({ ...record, judgeName: 'Hon. A. Reyes', version: 'v2' });
    const view = await show();
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: /^Modify/ }));
    expect(await screen.findByRole('form', { name: 'Correct the protection order' })).toBeInTheDocument();
    // The address is withheld from this reader: no field for it, so nothing typed can replace it.
    expect(screen.queryByRole('textbox', { name: /address/i })).toBeNull();
    expect((await axe(view.container)).violations).toEqual([]);

    await u.type(judge(), 'Hon. A. Reyes');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveProtectionOrder).toHaveBeenCalledTimes(1));
    const [id, details, version] = saveProtectionOrder.mock.calls[0] as [string, Record<string, unknown>, string];
    expect(id).toBe('o1');
    expect(version).toBe('v1');
    expect(details).toMatchObject({
      judgeName: 'Hon. A. Reyes',
      courtCaseNumber: 'MAG-2026-0099',
      restrainedAddress: null,
      conditions: [{ conditionId: 'c1', appliesTo: 'RestrainedPerson' }],
    });
    expect(await screen.findByText('Correction saved.')).toBeInTheDocument();
    expect(stopEditing).toHaveBeenCalled();

    // A new editing session starts without the last one's message.
    await u.click(screen.getByRole('button', { name: /^Modify/ }));
    expect(screen.queryByText('Correction saved.')).toBeNull();
  });

  it('refuses a save over someone else’s correction: the typing stays, read only, and Modify waits for the newest', async () => {
    saveProtectionOrder.mockRejectedValue(new ApiProblem(409, { code: 'concurrency', title: 'Changed' } as never));
    await show();
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: /^Modify/ }));
    await u.type(judge(), 'Hon. B. Ortiz');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    expect(await screen.findByText(/Someone saved this order after your edit began/)).toBeInTheDocument();
    expect(judge()).toHaveValue('Hon. B. Ortiz');
    expect(judge()).toHaveAttribute('readonly');
    expect(screen.queryByRole('button', { name: /^Modify/ })).toBeNull();
    expect(screen.getByRole('button', { name: 'Show the newest version' })).toBeInTheDocument();
  });

  it('offers no Modify to a writer who may not read names: the save needs them for the parties', async () => {
    user.permissions = ['protection-order.read', 'protection-order.write', 'records.read'];
    await show();
    expect(await screen.findByRole('heading', { name: 'Conditions and protected places' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Modify/ })).toBeNull();
  });

  it('offers no Modify to a reader who may not write', async () => {
    user.permissions = ['protection-order.read', 'records.read'];
    await show();
    expect(await screen.findByRole('heading', { name: 'Conditions and protected places' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Modify/ })).toBeNull();
    expect(screen.queryByRole('form', { name: 'Correct the protection order' })).toBeNull();
  });

  it('shows a holder no confidential detail until asked, reads them once, and forgets them on Hide', async () => {
    user.permissions = holder;
    record = { ...record, places: [place] };
    await show();
    const u = userEvent.setup();
    expect(await screen.findByRole('heading', { name: 'Confidential details' })).toBeInTheDocument();
    expect(readConfidential).not.toHaveBeenCalled();
    expect(screen.queryByText(/9 Hidden Way/)).toBeNull();

    await u.click(screen.getByRole('button', { name: 'Show confidential details' }));
    expect(await screen.findByText(/9 Hidden Way, Springfield, TX 75002/)).toBeInTheDocument();
    expect(screen.getByText('555-0100')).toBeInTheDocument();
    expect(screen.getByText(/Her office, 4th floor/)).toBeInTheDocument();
    expect(readConfidential).toHaveBeenCalledTimes(1);

    await u.click(screen.getByRole('button', { name: /Hide confidential details/ }));
    expect(screen.queryByText(/9 Hidden Way/)).toBeNull();
    expect(screen.getByRole('button', { name: 'Show confidential details' })).toBeInTheDocument();
    expect(readConfidential).toHaveBeenCalledTimes(1);
  });

  it('offers no confidential details to a reader without the permission, and reads none', async () => {
    await show();
    expect(await screen.findByRole('heading', { name: 'Conditions and protected places' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Confidential details' })).toBeNull();
    expect(readConfidential).not.toHaveBeenCalled();
  });

  it('edits the confidential details from a fresh read under the lock, and saves them on their own', async () => {
    user.permissions = holder;
    record = { ...record, places: [place] };
    saveProtectionOrderConfidential.mockResolvedValue(undefined);
    await show();
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Show confidential details' }));
    await screen.findByText('555-0100');
    // Not offered until the order's lock is held.
    expect(screen.queryByRole('button', { name: /Edit confidential details/ })).toBeNull();
    await u.click(screen.getByRole('button', { name: /^Modify/ }));
    // Taking the lock reads nothing confidential; editing does, once, to start from the newest.
    expect(readConfidential).toHaveBeenCalledTimes(1);
    await u.click(screen.getByRole('button', { name: /Edit confidential details/ }));
    await u.clear(await screen.findByRole('textbox', { name: 'Phone' }));
    expect(readConfidential).toHaveBeenCalledTimes(2);
    await u.type(phone(), '555-0199');

    // The correction's Save waits for them: it would release the lock and lose the typing. Held with the reason beside
    // it (roadmap 1.23, question 4), and the Save hotkey with it.
    const save = screen.getByRole('button', { name: /^Save$|^Save Alt/ });
    expect(save).toBeDisabled();
    expect(save).toHaveAccessibleDescription('Save or cancel the confidential details first: saving ends your edit.');
    await u.keyboard('{Alt>}s{/Alt}');
    expect(saveProtectionOrder).not.toHaveBeenCalled();
    // Not offered at all: the save's own refusal would put its message in the error summary.
    expect(screen.queryByText('Save or cancel the confidential details first.')).toBeNull();

    await u.click(screen.getByRole('button', { name: /Save confidential details/ }));
    await waitFor(() => expect(saveProtectionOrderConfidential).toHaveBeenCalledTimes(1));
    expect(saveProtectionOrder).not.toHaveBeenCalled();
    const [id, body] = saveProtectionOrderConfidential.mock.calls[0] as [string, Record<string, unknown>];
    expect(id).toBe('o1');
    expect(body).toEqual({
      contacts: [
        {
          partyId: 'p2',
          address: {
            street: '9 Hidden Way',
            city: 'Springfield',
            state: 'TX',
            zip: '75002',
            county: null,
            countyCode: null,
          },
          phone: '555-0199',
          workplaceName: null,
          workplaceAddress: null,
          childCareOrSchool: null,
        },
      ],
      places: [{ placeId: 'pl1', description: 'Her office, 4th floor' }],
    });
    expect(await screen.findByText('Confidential details saved.')).toBeInTheDocument();
    // The lock stays for the correction; one read after the save shows what the server has.
    expect(stopEditing).not.toHaveBeenCalled();
    await waitFor(() => expect(readConfidential).toHaveBeenCalledTimes(3));
  });

  it('keeps the typing when the confidential save is refused, with the error on its field', async () => {
    user.permissions = holder;
    saveProtectionOrderConfidential.mockRejectedValue(
      new ApiProblem(400, {
        code: 'validation',
        errors: { 'Contacts[0].Phone': ['That phone is not valid.'] },
      } as never),
    );
    await show();
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Show confidential details' }));
    await screen.findByText('555-0100');
    await u.click(screen.getByRole('button', { name: /^Modify/ }));
    await u.click(screen.getByRole('button', { name: /Edit confidential details/ }));
    await u.clear(await screen.findByRole('textbox', { name: 'Phone' }));
    await u.type(phone(), 'call her');
    await u.click(screen.getByRole('button', { name: /Save confidential details/ }));
    expect(await screen.findByText('That phone is not valid.')).toBeInTheDocument();
    expect(phone()).toHaveValue('call her');
    expect(screen.queryByText('Confidential details saved.')).toBeNull();
  });

  it('reads nothing confidential for the next order: what was shown on one does not carry over', async () => {
    user.permissions = holder;
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const view = render(
      <QueryClientProvider client={client}>
        <ProtectionOrderScreen id="o1" />
      </QueryClientProvider>,
    );
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Show confidential details' }));
    await screen.findByText('555-0100');
    expect(readConfidential).toHaveBeenCalledTimes(1);

    record = anOrder({ id: 'o2', recordNumber: 1043 });
    view.rerender(
      <QueryClientProvider client={client}>
        <ProtectionOrderScreen id="o2" />
      </QueryClientProvider>,
    );
    await screen.findByRole('heading', { level: 1, name: 'Protection order #1043' });
    expect(screen.getByRole('button', { name: 'Show confidential details' })).toBeInTheDocument();
    expect(screen.queryByText('555-0100')).toBeNull();
    expect(readConfidential).toHaveBeenCalledTimes(1);
  });
});
