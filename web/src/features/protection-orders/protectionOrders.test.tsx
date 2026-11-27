// The protection order screens with the router and the API replaced: the list's URL rules, the words for the server's
// values, the order page (the status sentence first, withheld values said as withheld), and the name section, which a
// user without protection-order.read never sees and never fetches.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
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
    queryFn: () => Promise.resolve(order),
  }),
}));
vi.mock('../locations/api', () => ({
  displayNamesQuery: () => ({ queryKey: ['users'], queryFn: () => Promise.resolve({}) }),
}));

const { ProtectionOrdersOnName } = await import('./ProtectionOrdersOnName');
const { ProtectionOrderScreen } = await import('./ProtectionOrderScreen');
const { protectionOrderListSearch, withDefaults } = await import('./listSearch');
const { expiryText, relationLabel, serviceLabel, statusLabel } = await import('./labels');

function mount(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
}

const sentence =
  "In effect. Served 2026-11-20 in person. Expires 2027-01-15. Per this agency's records: confirm in TCIC.";

function anOrder(overrides: Partial<ProtectionOrder> = {}): ProtectionOrder {
  return {
    id: 'o1',
    recordNumber: 1042,
    typeId: 't1',
    typeLabel: 'Magistrate’s order for emergency protection',
    issuingCourtName: 'Magistrate, Precinct 2',
    issuingCourtOri: null,
    issuingState: 'TX',
    judgeName: null,
    courtCaseNumber: 'MAG-2026-0099',
    issuedOn: '2026-11-19',
    effectiveOn: '2026-11-19',
    expiryKind: 'Date',
    expiresOn: '2027-01-15',
    expiresAtTime: null,
    receivedOn: '2026-11-20',
    receivedFrom: 'Magistrate',
    bradyIndicator: 'NotDetermined',
    restrainedAddress: null,
    restrainedAddressWithheld: true,
    otherTerms: null,
    status: 'InEffect',
    expiringSoon: false,
    inForce: true,
    statusSentence: sentence,
    parties: [
      {
        id: 'p1',
        role: 'Restrained',
        nameId: 'n1',
        nameRecordNumber: 7,
        displayName: 'ROE, RAY',
        dateOfBirth: null,
        nameAsOnOrder: null,
        relationshipId: null,
        relationshipLabel: null,
        courtExcludedDetails: false,
        applicantAddressProtected: false,
        pseudonymOnFile: false,
        addressConfidentialityParticipant: false,
      },
      {
        id: 'p2',
        role: 'Protected',
        nameId: 'n2',
        nameRecordNumber: null,
        displayName: null,
        dateOfBirth: null,
        nameAsOnOrder: null,
        relationshipId: null,
        relationshipLabel: null,
        courtExcludedDetails: false,
        applicantAddressProtected: false,
        pseudonymOnFile: false,
        addressConfidentialityParticipant: false,
      },
    ],
    conditions: [],
    places: [],
    advisories: [{ code: 'confirm', message: 'Confirm the expiry with the court.' }],
    hasConfidentialDetails: true,
    isLocked: false,
    lockedByUserId: null,
    createdAtUtc: null,
    version: 'v1',
    serviceState: 'Served',
    history: {
      service: [
        {
          id: 's1',
          modificationId: null,
          outcome: 'Served',
          servedOn: '2026-11-20',
          servedAtTime: null,
          methodId: null,
          methodLabel: null,
          servedByUserId: null,
          servedByText: 'Constable, Precinct 2',
          place: null,
          placeWithheld: true,
          notes: null,
          recordedByUserId: 'u1',
          recordedAtUtc: '2026-11-20T15:00:00',
          withdrawal: null,
        },
      ],
      modifications: [],
      expiryChanges: [],
      custodyNotices: [],
      terminations: [],
      relatedOrders: [],
    },
    linkedIncident: null,
    linkedArrest: null,
    ...overrides,
  };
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
    expect(screen.getByText(/Withheld: it is a protected person's address/)).toBeInTheDocument();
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

  it('says so when the person is on no order of the agency', async () => {
    permissions = ['name.read', 'protection-order.read'];
    onName = [];
    mount(<ProtectionOrdersOnName nameId="n1" />);
    expect(
      await screen.findByText('No protection orders on record for this person in this agency.'),
    ).toBeInTheDocument();
  });
});
