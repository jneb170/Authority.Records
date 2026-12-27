// The protection order screens with the router and the API replaced: the list's URL rules, the words for the server's
// values, the order page (the status sentence first, withheld values said as withheld), and the name section, which a
// user without protection-order.read never sees and never fetches.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { ProtectionOrder, ProtectionOrderOnName } from './api';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
}));

let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

const fetched: string[] = [];
let onName: ProtectionOrderOnName[] = [];
let order: ProtectionOrder;
let readFails: Error | null = null;
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  protectionOrdersOnNameQuery: (nameId: string) => ({
    queryKey: ['protection-orders', 'on-name', nameId],
    queryFn: () => {
      fetched.push(nameId);
      return Promise.resolve(onName);
    },
  }),
  protectionOrderQuery: (id: string) => ({
    queryKey: ['protection-orders', 'detail', id],
    queryFn: () => (readFails ? Promise.reject(readFails) : Promise.resolve(order)),
  }),
}));
vi.mock('../locations/api', () => ({
  displayNamesQuery: () => ({ queryKey: ['users'], queryFn: () => Promise.resolve({}) }),
}));

const { ProtectionOrdersOnName } = await import('./ProtectionOrdersOnName');
const { ProtectionOrderScreen } = await import('./ProtectionOrderScreen');
const { protectionOrderListSearch, withDefaults } = await import('./listSearch');
const { expiryText, relationLabel, serviceLabel, statusLabel } = await import('./labels');
const { anOrder, sentence } = await import('./testOrder');
const { createdOrderId } = await import('./api');

function mount(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
}

describe('the list URL', () => {
  it('falls back to the defaults for values it does not know', () => {
    const search = protectionOrderListSearch.parse({ status: 'Whatever', served: 'yes', size: 7, sort: 'name' });
    expect(withDefaults(search)).toEqual(
      expect.objectContaining({
        status: undefined,
        served: undefined,
        sort: 'expires',
        desc: false,
        page: 1,
        size: 50,
      }),
    );
  });

  it('keeps a record number typed in the box as text, and drops one longer than a court case number', () => {
    expect(protectionOrderListSearch.parse({ q: 1042 }).q).toBe('1042');
    expect(protectionOrderListSearch.parse({ q: 'x'.repeat(51) }).q).toBeUndefined();
  });
});

describe('the answer to an order entered', () => {
  it('gives the new order’s id, and none to a role that may enter orders but not read them', () => {
    expect(createdOrderId({ id: 'f2b9c1de-0000-4000-8000-000000000001', recordNumber: 1042, advisories: [] })).toBe(
      'f2b9c1de-0000-4000-8000-000000000001',
    );
    expect(createdOrderId({ recordNumber: 1042 })).toBeUndefined();
  });
});

describe('the words for the server values', () => {
  it('names each status and service state, and a value it does not know as the server spells it', () => {
    expect(statusLabel('ExpiryNotRecorded')).toBe('Expiry not recorded');
    expect(serviceLabel('ModificationNotServed')).toBe('Latest modification not served');
    expect(statusLabel('SomethingNew' as never)).toBe('SomethingNew');
  });

  it('reads a related order from this order’s side', () => {
    expect(relationLabel('Supersedes', false)).toBe('Supersedes');
    expect(relationLabel('Supersedes', true)).toBe('Superseded by');
  });

  it('says how the order states its end', () => {
    expect(expiryText('NonExpiring', null, null)).toBe('Does not expire');
    expect(expiryText('NotStated', null, null)).toBe('Not stated on the order');
    expect(expiryText('Date', '2027-01-15', '17:00:00')).toBe('2027-01-15 at 17:00 (as on the order)');
  });
});

describe('the order page', () => {
  it('puts the status sentence first and says what is withheld, with nothing confidential on screen', async () => {
    permissions = ['protection-order.read'];
    order = anOrder();
    const { container } = mount(<ProtectionOrderScreen id="o1" />);

    expect(await screen.findByText(sentence)).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'Protection order #1042' })).toBeInTheDocument();
    // The app's words, never in the look of a typed address.
    expect(screen.getByText(/Withheld: it is a protected person's address/)).toHaveClass('standIn');
    expect(screen.getByText(/place withheld \(a protected address\)/)).toBeInTheDocument();
    expect(screen.getByText('Confirm the expiry with the court.')).toBeInTheDocument();
    expect(screen.getByText(/Confidential details are recorded/)).toBeInTheDocument();
    // Without incident.read and arrest.read, the links the server withholds are not rows at all, never "None".
    expect(screen.queryByText('Incident', { selector: 'dt' })).toBeNull();
    expect(screen.queryByText('Arrest', { selector: 'dt' })).toBeNull();
    // A party whose name the server withholds is said to be withheld, with no link to a page the reader cannot open.
    expect(screen.getByText(/Name withheld/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Name record' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });
});

describe('a juvenile restrained person', () => {
  it("says their address is withheld as a juvenile's, not as a protected person's", async () => {
    permissions = ['protection-order.read'];
    order = { ...anOrder(), restrainedAddressWithheld: false, restrainedJuvenileDetailsWithheld: true };
    mount(<ProtectionOrderScreen id="o1" />);

    expect(await screen.findByText(sentence)).toBeInTheDocument();
    expect(
      screen.getByText(/Withheld: the restrained person was a juvenile when the order was issued/),
    ).toBeInTheDocument();
    expect(screen.queryByText(/Withheld: it is a protected person's address/)).toBeNull();
    expect(screen.getByText(/place withheld \(a protected address, or the restrained person's/)).toBeInTheDocument();
  });
});

describe('a failed read again', () => {
  afterEach(() => {
    readFails = null;
  });

  function mountCached() {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    // What an earlier read put in the cache; mounting reads it again, and that read fails.
    client.setQueryData(['protection-orders', 'detail', 'o1'], order);
    return render(
      <QueryClientProvider client={client}>
        <ProtectionOrderScreen id="o1" />
      </QueryClientProvider>,
    );
  }

  it('keeps the order on screen, with the warning', async () => {
    permissions = ['protection-order.read'];
    order = anOrder();
    readFails = new ApiProblem(500, { code: 'server-error', title: 'Server error' });
    mountCached();
    expect(await screen.findByText(/Could not read the protection order again/)).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'Protection order #1042' })).toBeInTheDocument();
    expect(screen.getByText(sentence)).toBeInTheDocument();
  });

  it('withdraws the order when the read again is refused: the server decides who may see it', async () => {
    permissions = ['protection-order.read'];
    order = anOrder();
    readFails = new ApiProblem(403, { code: 'forbidden', title: 'Forbidden', detail: 'You may not read orders.' });
    mountCached();
    expect(await screen.findByText('You may not read orders.')).toBeInTheDocument();
    expect(screen.queryByText(sentence)).toBeNull();
  });
});

describe('the name section', () => {
  beforeEach(() => {
    fetched.length = 0;
  });

  it('renders nothing and asks for nothing without protection-order.read', () => {
    permissions = ['name.read'];
    const { container } = mount(<ProtectionOrdersOnName nameId="n1" />);
    expect(container).toBeEmptyDOMElement();
    expect(fetched).toEqual([]);
  });

  it('lists the person’s orders with their side, status and sentence', async () => {
    permissions = ['name.read', 'protection-order.read'];
    onName = [
      {
        id: 'o1',
        recordNumber: 1042,
        restricted: false,
        role: 'Restrained',
        typeLabel: 'Protective order',
        status: 'InEffect',
        expiringSoon: true,
        inForce: true,
        statusSentence: sentence,
        expiryKind: 'Date',
        expiresOn: '2027-01-15',
        expiresAtTime: null,
        otherParties: [{ nameId: 'n2', nameRecordNumber: 8, displayName: null }],
        conditions: ['Stay away from the residence'],
        places: [],
        advisories: [],
        serviceState: 'NoServiceRecorded',
        custody: null,
      },
    ];
    const { container } = mount(<ProtectionOrdersOnName nameId="n1" />);

    expect(await screen.findByRole('link', { name: 'Order #1042' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 2, name: 'Protection orders' })).toBeInTheDocument();
    expect(screen.getByText('In effect, expiring soon')).toBeInTheDocument();
    expect(screen.getByText('Protects: Name #8')).toBeInTheDocument();
    expect(fetched).toEqual(['n1']);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows a restricted item as its sentence alone, first, with no number, side, status or link', async () => {
    permissions = ['name.read', 'protection-order.read'];
    const restrictedSentence =
      'Restricted order on file: an order in force may name this person under a record you cannot see. Contact records staff; confirm before acting.';
    onName = [
      {
        id: null,
        recordNumber: null,
        restricted: true,
        role: null,
        typeLabel: null,
        status: null,
        expiringSoon: false,
        inForce: true,
        statusSentence: restrictedSentence,
        expiryKind: null,
        expiresOn: null,
        expiresAtTime: null,
        otherParties: [],
        conditions: [],
        places: [],
        advisories: [],
        serviceState: null,
        custody: null,
      },
    ];
    const { container } = mount(<ProtectionOrdersOnName nameId="n1" />);

    expect(await screen.findByText(restrictedSentence)).toBeInTheDocument();
    expect(screen.getByText('Restricted order on file')).toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
    expect(screen.queryByText(/No protection orders on record/)).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says so when the person is on no order of the agency', async () => {
    permissions = ['name.read', 'protection-order.read'];
    onName = [];
    mount(<ProtectionOrdersOnName nameId="n1" />);
    expect(
      await screen.findByText('No protection orders on record for this person in this agency.'),
    ).toBeInTheDocument();
  });
});
