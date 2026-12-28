// The queue and the request page with the API replaced: the queue marks a request due soon in words and links it; the
// request shows each date with its provision, the Attorney General warning, its incidents and copies only to a reader
// of incidents, the copy actions only to release.prepare, the outstanding pseudonym duties, and its steps.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { ReleaseRequest, VictimPseudonym } from './api';
import { testListItem, testRequest } from './testRelease';

const navigate = vi.fn(() => Promise.resolve());
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: Record<string, string> }) => (
    <a href={`/app${Object.entries(params ?? {}).reduce((t, [k, v]) => t.replace(`$${k}`, v), to)}`}>{children}</a>
  ),
  useNavigate: () => navigate,
}));
let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] } | null | undefined, p: string) => !!u?.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
vi.mock('../../layout/shortcuts', () => ({ useShortcuts: () => undefined, showBinding: () => '' }));

let request: ReleaseRequest;
let pseudonyms: VictimPseudonym[] = [];
const listAnswer = vi.fn();
const createCopy = vi.fn();
const startLetter = vi.fn();
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  releaseListQuery: () => ({ queryKey: ['release', 'list'], queryFn: () => listAnswer() as unknown }),
  releaseRequestQuery: (id: string) => ({
    queryKey: ['release', 'request', id],
    queryFn: () => Promise.resolve(request),
  }),
  incidentPseudonymsQuery: (id: string) => ({
    queryKey: ['release', 'pseudonyms', id],
    queryFn: () => Promise.resolve(pseudonyms),
  }),
  createCopy: (...args: unknown[]) => createCopy(...args) as unknown,
  startLetter: (...args: unknown[]) => startLetter(...args) as unknown,
}));

const { ReleaseQueueScreen } = await import('./ReleaseQueueScreen');
const { ReleaseRequestScreen } = await import('./ReleaseRequestScreen');

const client = () => new QueryClient({ defaultOptions: { queries: { retry: false } } });

beforeEach(() => {
  permissions = [
    'release.read',
    'release.write',
    'release.prepare',
    'incident.read',
    'records.read',
    'records.pseudonym',
  ];
  request = testRequest();
  pseudonyms = [];
  createCopy.mockReset().mockResolvedValue({ id: 'copy-1' });
  startLetter.mockReset().mockResolvedValue({ id: 'letter-1' });
  listAnswer.mockReset().mockResolvedValue({ items: [testListItem()], totalCount: 1, pageNumber: 1, pageSize: 50 });
});

describe('the queue', () => {
  it('lists each request by its next date, the flag in words, linked to the request', async () => {
    const { container } = render(
      <QueryClientProvider client={client()}>
        <ReleaseQueueScreen params={{ status: 'NotClosed', due: 'All', mine: false, page: 1, size: 50 }} />
      </QueryClientProvider>,
    );
    expect(await screen.findByText('R-2026-000003')).toBeInTheDocument();
    expect(screen.getAllByText('Due soon').length).toBeGreaterThan(0);
    expect(screen.getByText('2 business days left')).toBeInTheDocument();
    expect(screen.getByText('Response due')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Log a request' })).toHaveAttribute('href', '/app/release/new');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('marks a request with a final letter nobody marked sent', async () => {
    listAnswer.mockResolvedValue({
      items: [testListItem({ lettersNotSent: 1 })],
      totalCount: 1,
      pageNumber: 1,
      pageSize: 50,
    });
    render(
      <QueryClientProvider client={client()}>
        <ReleaseQueueScreen params={{ status: 'NotClosed', due: 'All', mine: false, page: 1, size: 50 }} />
      </QueryClientProvider>,
    );
    expect((await screen.findAllByText('Letter not sent')).length).toBeGreaterThan(0);
  });

  it('offers no logging without release.write, and says when nothing is open', async () => {
    permissions = ['release.read'];
    listAnswer.mockResolvedValue({ items: [], totalCount: 0, pageNumber: 1, pageSize: 50 });
    render(
      <QueryClientProvider client={client()}>
        <ReleaseQueueScreen params={{ status: 'NotClosed', due: 'All', mine: false, page: 1, size: 50 }} />
      </QueryClientProvider>,
    );
    expect(await screen.findByText('No open requests. Log one when it arrives.')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Log a request' })).toBeNull();
  });
});

describe('the request', () => {
  const mount = () =>
    render(
      <QueryClientProvider client={client()}>
        <ReleaseRequestScreen id={request.id} />
      </QueryClientProvider>,
    );

  it('shows each date with the provision it comes from, the copies and the steps', async () => {
    request = testRequest({
      copies: [
        {
          id: 'copy-1',
          sequence: 1,
          kind: 'BasicInformation',
          status: 'Draft',
          incidentId: '33333333-3333-4333-8333-333333333333',
          recordNumber: 10014,
          createdAtUtc: '2026-12-01T15:00:00',
          issuedAtUtc: null,
        },
      ],
      entries: [
        {
          kind: 'Note',
          label: 'Note',
          onDate: '2026-11-25',
          note: 'Called the requester.',
          atUtc: '2026-11-25T16:00:00',
          byName: 'Jordan Pell',
        },
      ],
    });
    const { container } = mount();
    expect(await screen.findByRole('heading', { name: 'R-2026-000003' })).toBeInTheDocument();
    expect(screen.getByText("Gov't Code 552.301(b)")).toBeInTheDocument();
    expect(screen.getByText("Gov't Code 552.221(d)")).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Incident 26-004600' })).toHaveAttribute(
      'href',
      '/app/incidents/33333333-3333-4333-8333-333333333333',
    );
    expect(screen.getByRole('link', { name: 'Copy 1: Basic information' })).toHaveAttribute(
      'href',
      '/app/release/copies/copy-1',
    );
    expect(screen.getByText('Called the requester.')).toBeInTheDocument();
    expect(screen.getByText(/never printed on a copy/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('warns that an Attorney General decision is needed', async () => {
    request = testRequest({
      rulingNeeded:
        "An issued copy withholds information under an exception that needs an Attorney General decision: request one by 12/08/2026 (Gov't Code 552.301(b)).",
    });
    mount();
    expect(await screen.findByText('An Attorney General decision is needed')).toBeInTheDocument();
  });

  it('starts a copy of a named incident and opens it', async () => {
    const u = userEvent.setup();
    mount();
    await u.click(await screen.findByRole('button', { name: 'Prepare basic information' }));
    expect(createCopy).toHaveBeenCalledWith(request.id, {
      incidentId: '33333333-3333-4333-8333-333333333333',
      kind: 'BasicInformation',
    });
    expect(navigate).toHaveBeenCalledWith({ to: '/release/copies/$copyId', params: { copyId: 'copy-1' } });
  });

  it('withholds incidents and copies from a reader of no incidents, and offers no copy without release.prepare', async () => {
    permissions = ['release.read', 'release.write'];
    request = testRequest({ incidents: null, incidentIds: null, copies: null });
    mount();
    expect(await screen.findByRole('heading', { name: 'R-2026-000003' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Incidents and release copies' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Prepare basic information' })).toBeNull();
  });

  it('lists the pseudonym duties still outstanding', async () => {
    pseudonyms = [
      {
        id: 'p1',
        involvementId: 'i1',
        pseudonym: 'T.S.',
        basis: 'StalkingRecordingIndecentAssault',
        basisLabel: 'Stalking victim (CCP ch. 58, subch. D)',
        basisCitation: null,
        formReceivedOn: '2026-11-20',
        dutiesDone: [],
        outstandingDuties: ['ProsecutorNotified'],
        version: 'p-v1',
      },
    ];
    mount();
    expect(await screen.findByRole('heading', { name: 'Pseudonym duties outstanding' })).toBeInTheDocument();
    expect(screen.getByText(/Prosecutor notified of the pseudonym/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Record a duty' })).toBeInTheDocument();
  });

  it('lists a copy of an incident the request no longer names', async () => {
    request = testRequest({
      copies: [
        {
          id: 'copy-9',
          sequence: 2,
          kind: 'Report',
          status: 'Issued',
          incidentId: '99999999-9999-4999-8999-999999999999',
          recordNumber: 10001,
          createdAtUtc: '2026-12-01T15:00:00',
          issuedAtUtc: '2026-12-02T15:00:00',
        },
      ],
    });
    mount();
    const others = await screen.findByRole('list', { name: 'Copies of incidents the request no longer names' });
    expect(others).toHaveTextContent('Copy 2: Release copy of the report');
    expect(others).toHaveTextContent('of incident record 10001');
  });

  it('lists its letters, says which is final and not sent, and starts a draft of a kind the state offers', async () => {
    request = testRequest({
      letters: [
        {
          id: '44444444-4444-4444-8444-444444444444',
          sequence: 1,
          number: 'R-2026-000003-L1',
          kind: 'MoreTime',
          kindLabel: 'More time needed',
          status: 'Final',
          notSent: true,
          createdAtUtc: '2026-12-01T15:00:00',
          finalAtUtc: '2026-12-01T16:00:00',
          sentOn: null,
          sentMethod: null,
          outputNumber: 'OUT-2026-000041',
        },
      ],
    });
    const u = userEvent.setup();
    mount();
    const letters = await screen.findByRole('region', { name: 'Letters to the requester' });
    expect(within(letters).getByRole('link', { name: 'Letter 1: More time needed' })).toHaveAttribute(
      'href',
      '/app/release/22222222-2222-4222-8222-222222222222/letters/44444444-4444-4444-8444-444444444444',
    );
    expect(within(letters).getByText('Final, not sent')).toBeInTheDocument();
    expect(within(letters).getByRole('button', { name: 'Start the draft' })).toBeDisabled();
    await u.click(within(letters).getByRole('button', { name: /Write a letter/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      "Request for clarification (Gov't Code 552.222)",
      "No responsive information (Gov't Code 552.221(f))",
    ]);
    await u.click(screen.getByRole('option', { name: /No responsive information/ }));
    await u.click(within(letters).getByRole('button', { name: 'Start the draft' }));
    expect(startLetter).toHaveBeenCalledWith(request.id, 'NoRecords');
    expect(navigate).toHaveBeenCalledWith({
      to: '/release/$requestId/letters/$letterId',
      params: { requestId: request.id, letterId: 'letter-1' },
    });

    // Closing warns of the letter nobody marked sent; it does not refuse.
    await u.click(screen.getByRole('button', { name: 'Close' }));
    const dialog = await screen.findByRole('dialog', { name: 'Close the request' });
    expect(within(dialog).getByText(/A final letter on this request is not marked sent/)).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Close the request' })).toBeEnabled();
  });

  it('offers a reader without release.write no letter to start', async () => {
    permissions = ['release.read'];
    mount();
    const letters = await screen.findByRole('region', { name: 'Letters to the requester' });
    expect(within(letters).getByText('No letter written here yet.')).toBeInTheDocument();
    expect(within(letters).queryByRole('button')).toBeNull();
  });

  it('offers a closed request only a note and reopening', async () => {
    request = testRequest({ status: 'Closed', statusLabel: 'Closed', disposition: 'ReleasedInFull' });
    mount();
    expect(await screen.findByRole('button', { name: 'Add a note' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reopen' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Assign to me|Unassign/ })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Correct details' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Prepare basic information' })).toBeNull();
  });
});
