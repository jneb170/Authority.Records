// The call screens with the router and the API replaced: what the list and a call show and to whom, that a typed search
// never reaches the URL, that the caller and remarks are read only when asked for, and a report's link to a call.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../../api/agency';
import type { RecordSource } from '../incoming/api';
import type { PossibleDuplicate } from '../incidents/api';
import type { Call, CallListItem } from './api';
import { withDefaults } from './listSearch';
import { aCall } from './testCall';

const navigate = vi.fn<(to: { search: (prev: object) => object; state: (prev: object) => object }) => Promise<void>>(
  () => Promise.resolve(),
);
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, className, to }: { children: ReactNode; className?: string; to: string }) => (
    <a href={`/app${to}`} className={className}>
      {children}
    </a>
  ),
  useNavigate: () => navigate,
}));
vi.mock('../../components/typedSearch', async (original) => ({
  ...(await original<typeof import('../../components/typedSearch')>()),
  useTypedSearch: () => undefined,
}));

const everything = ['call.read', 'call.remarks', 'incident.read', 'incident.write', 'interface.review'];
let permissions = everything;
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
const settings = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } as AgencySettings;
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings }) }));

let call: Call = aCall();
let linkedCalls: CallListItem[] = [];
let sources: RecordSource[] = [];
let duplicates: PossibleDuplicate[] = [];
const remarks = vi.fn();
const search = vi.fn();
const link = vi.fn();
const answer = (data: unknown) => Promise.resolve({ data, response: new Response(null, { status: 200 }) });
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string) => {
      if (path === '/api/v1/calls/{id}') return answer(call);
      if (path === '/api/v1/calls/{id}/remarks') return answer(remarks());
      if (path === '/api/v1/incidents/{id}/sources') return answer(sources);
      throw new Error(path);
    },
    POST: (path: string, init: { body: Record<string, unknown> }) => {
      if (path === '/api/v1/calls/search') {
        search(init.body);
        return answer({ items: linkedCalls, totalCount: linkedCalls.length, pageNumber: 1, pageSize: 50 });
      }
      if (path === '/api/v1/incidents/possible-duplicates') return answer(duplicates);
      if (path === '/api/v1/calls/{id}/links') return answer(link(init.body));
      throw new Error(path);
    },
  },
}));

const { CallListScreen } = await import('./CallListScreen');
const { CallScreen } = await import('./CallScreen');
const { DispatchCard } = await import('./DispatchCard');

function mount(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
}

const listed = (change: Partial<CallListItem> = {}): CallListItem => ({ ...aCall(), reports: 0, ...change });
const source = (change: Partial<RecordSource> = {}): RecordSource => ({
  id: 'r1',
  connectionId: 'c1',
  connectionName: 'Example CAD',
  messageId: 'm1',
  suggestionId: 's1',
  madeReport: true,
  fields: [],
  acceptedBy: 'Sam Ruiz',
  acceptedUtc: '2026-12-20T21:00:00Z',
  undoneBy: null,
  undoneUtc: null,
  draftedFor: null,
  ...change,
});

beforeEach(() => {
  permissions = everything;
  call = aCall();
  linkedCalls = [];
  sources = [];
  duplicates = [];
  vi.clearAllMocks();
});

describe('the calls list', () => {
  it('shows each call as dispatch sent it, and which still needs a report', async () => {
    linkedCalls = [
      listed({ id: 'a' }),
      listed({ id: 'b', callNumber: '26-1002', address: null, city: null, units: null, reports: 2 }),
    ];
    const { container } = mount(<CallListScreen params={withDefaults({})} />);
    const table = await screen.findByRole('grid', { name: 'Calls' });
    const first = await within(table).findByRole('row', { name: /26-1001/ });
    expect(first).toHaveTextContent('BURGLARY');
    expect(first).toHaveTextContent('100 Main St, Plano');
    expect(first).toHaveTextContent('Needs a report');
    const next = within(table).getByRole('row', { name: /26-1002/ });
    expect(next).toHaveTextContent('Not sent');
    expect(next).toHaveTextContent('2 reports');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('keeps what is typed out of the URL, and the codes in it', async () => {
    mount(<CallListScreen params={withDefaults({ from: '2026-12-20' })} />);
    const user = userEvent.setup();
    await user.type(screen.getByRole('searchbox', { name: 'Call number or address' }), ' Main St ');
    await user.click(screen.getByRole('checkbox', { name: 'My calls only' }));
    await user.click(screen.getByRole('button', { name: 'Search' }));
    const { search: inUrl, state } = navigate.mock.lastCall?.[0] ?? {};
    expect(inUrl?.({})).toEqual(expect.objectContaining({ from: '2026-12-20', mine: true, page: 1 }));
    expect(JSON.stringify(inUrl?.({}))).not.toContain('Main');
    expect(state?.({})).toEqual({ typedSearch: { calls: { q: 'Main St' } } });
  });

  it('asks the server for calls that need a report and have none', async () => {
    mount(<CallListScreen params={withDefaults({ need: 'Needed', hasReport: false })} />);
    await waitFor(() =>
      expect(search).toHaveBeenCalledWith(expect.objectContaining({ reportNeed: 'Needed', hasReport: false })),
    );
    expect(screen.getByRole('button', { name: /Report/ })).toHaveTextContent('Needs a report, has none');
    expect(await screen.findByText('No call matches your filters.')).toBeInTheDocument();
  });

  it('offers the import to a reviewer only', () => {
    permissions = ['call.read'];
    mount(<CallListScreen params={withDefaults({})} />);
    expect(screen.queryByRole('link', { name: 'Import a file' })).toBeNull();
  });
});

describe('a call', () => {
  it('shows what dispatch sent, without the caller or the remarks', async () => {
    const { container } = mount(<CallScreen callId={call.id} />);
    expect(await screen.findByRole('heading', { level: 1, name: 'Call 26-1001' })).toBeInTheDocument();
    const facts = screen.getByRole('region', { name: 'What dispatch sent' });
    expect(facts).toHaveTextContent('Received asTHEFT');
    expect(facts).toHaveTextContent('1A12 (Unit A12)');
    expect(facts).not.toHaveTextContent('Officers');
    expect(screen.getByRole('region', { name: 'Times' })).toHaveTextContent('Dispatched');
    expect(screen.getByRole('region', { name: 'Times' })).not.toHaveTextContent('Cleared');
    expect(screen.getByRole('link', { name: 'Start a report' })).toBeInTheDocument();
    expect(remarks).not.toHaveBeenCalled();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('reads the caller and the remarks once for each time they are opened', async () => {
    remarks.mockReturnValue({
      callId: call.id,
      callerName: 'Pat Example',
      callerPhone: null,
      callerAddress: null,
      remarks: 'Door was open.',
    });
    mount(<CallScreen callId={call.id} />);
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Show the caller and remarks' }));
    expect(await screen.findByText('Pat Example')).toBeInTheDocument();
    act(() => void window.dispatchEvent(new Event('visibilitychange')));
    await act(() => Promise.resolve());
    expect(remarks).toHaveBeenCalledTimes(1);
    await user.click(screen.getByRole('button', { name: 'Hide the caller and remarks' }));
    expect(screen.queryByText('Pat Example')).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Show the caller and remarks' }));
    await waitFor(() => expect(remarks).toHaveBeenCalledTimes(2));
  });

  it('does not read the remarks again when a report is linked while they are open', async () => {
    remarks.mockReturnValue({
      callId: call.id,
      callerName: 'Pat Example',
      callerPhone: null,
      callerAddress: null,
      remarks: null,
    });
    duplicates = [
      {
        incidentId: 'a',
        incidentNum: 'N-a',
        recordNumber: 1,
        status: 'Open',
        cfsNumber: '26-1001',
        location: null,
        minutesApart: null,
        occurredOnUtc: null,
        sameCfsNumber: true,
        sameLocationNearTime: false,
      },
    ];
    mount(<CallScreen callId={call.id} />);
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Show the caller and remarks' }));
    expect(await screen.findByText('Pat Example')).toBeInTheDocument();
    call = aCall({ typeClosed: 'ROBBERY' });
    await user.click(await screen.findByRole('button', { name: 'This is its report: N-a' }));
    await user.click(await screen.findByRole('button', { name: 'Link them' }));
    // The call itself is read again, and shows it.
    expect(await screen.findByText(/^ROBBERY, received/)).toBeInTheDocument();
    expect(remarks).toHaveBeenCalledTimes(1);
  });

  it('only says that they were sent to a role that may not read them', async () => {
    permissions = ['call.read'];
    mount(<CallScreen callId={call.id} />);
    expect(await screen.findByText(/Dispatch sent the caller and remarks\. Your role does not/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Show the/ })).toBeNull();
    expect(screen.queryByRole('link', { name: /Start a/ })).toBeNull();
  });

  it('offers a report with its number for linking, not one voided, linked or matched by place alone', async () => {
    const match = (id: string, change: Partial<PossibleDuplicate> = {}): PossibleDuplicate => ({
      incidentId: id,
      incidentNum: `N-${id}`,
      recordNumber: 1,
      status: 'Open',
      cfsNumber: '26-1001',
      location: null,
      minutesApart: null,
      occurredOnUtc: null,
      sameCfsNumber: true,
      sameLocationNearTime: false,
      ...change,
    });
    duplicates = [
      match('a'),
      match('b', { status: 'Voided' }),
      match('c', { sameCfsNumber: false, sameLocationNearTime: true }),
      match('d'),
    ];
    call = aCall({
      reports: [
        {
          incidentId: 'd',
          incidentNum: 'N-d',
          recordNumber: 4,
          status: 'Open',
          linkedUtc: '2026-12-20T21:00:00Z',
          linkedBy: null,
        },
        {
          incidentId: 'e',
          incidentNum: 'N-e',
          recordNumber: 5,
          status: 'Draft',
          linkedUtc: '2026-12-20T22:00:00Z',
          linkedBy: 'Ana Lee',
        },
      ],
    });
    mount(<CallScreen callId={call.id} />);
    // Nobody linked it: its draft was started by itself.
    expect(await screen.findByText(/^Draft started automatically .*15:00 CST$/)).toBeInTheDocument();
    expect(screen.getByText(/^Linked .*16:00 CST by Ana Lee$/)).toBeInTheDocument();
    const user = userEvent.setup();
    const offer = await screen.findByRole('button', { name: 'This is its report: N-a' });
    expect(screen.getAllByRole('button', { name: /This is its report/ })).toHaveLength(1);
    await user.click(offer);
    expect(link).not.toHaveBeenCalled();
    const question = await screen.findByRole('alertdialog', { name: 'Link call 26-1001 to incident N-a?' });
    expect(question).toHaveTextContent('A link cannot be taken off.');
    await user.click(within(question).getByRole('button', { name: 'Link them' }));
    await waitFor(() => expect(link).toHaveBeenCalledExactlyOnceWith({ incidentId: 'a' }));
    // Its button goes, so what was done is said and has the focus.
    await waitFor(() => expect(screen.getByText('Incident N-a is linked to this call.')).toHaveFocus());
  });
});

describe('dispatch on a report', () => {
  it('shows nothing where no other system had a part in it', async () => {
    const { container } = mount(<DispatchCard incidentId="i1" settings={settings} />);
    await waitFor(() => expect(search).toHaveBeenCalled());
    expect(container).toBeEmptyDOMElement();
  });

  it('shows the call and each accepted suggestion, with who undid one', async () => {
    linkedCalls = [listed({ dispatchReportNumber: 'D-77' })];
    sources = [
      source(),
      source({
        id: 'r2',
        madeReport: false,
        fields: ['CallNumber', 'Location'],
        undoneBy: 'Ana Lee',
        undoneUtc: '2026-12-20T22:00:00Z',
      }),
    ];
    mount(<DispatchCard incidentId="i1" settings={settings} />);
    const card = await screen.findByRole('region', { name: 'Dispatch' });
    expect(await within(card).findByRole('link', { name: 'Call 26-1001' })).toBeInTheDocument();
    expect(card).toHaveTextContent('D-77');
    expect(await within(card).findByText('Started from a message of Example CAD.')).toBeInTheDocument();
    expect(card).toHaveTextContent('Example CAD changed the call number and the place.');
    expect(card).toHaveTextContent(/Undone by Ana Lee/);
    // Only the one not undone can still be.
    expect(within(card).getAllByRole('link', { name: /undo it/ })).toHaveLength(1);
  });

  it('says a draft was started by itself, and for whom', async () => {
    sources = [source({ acceptedBy: null, draftedFor: 'Olive Ortiz' })];
    mount(<DispatchCard incidentId="i1" settings={settings} />);
    const card = await screen.findByRole('region', { name: 'Dispatch' });
    expect(await within(card).findByText(/^Draft started automatically for Olive Ortiz, .+\.$/)).toBeInTheDocument();
    expect(card).not.toHaveTextContent('Accepted by');
  });

  it('says a report was changed by itself', async () => {
    sources = [source({ acceptedBy: null, draftedFor: null, madeReport: false, fields: ['ReportedOn'] })];
    mount(<DispatchCard incidentId="i1" settings={settings} />);
    expect(await screen.findByText('Example CAD changed when it was reported.')).toBeInTheDocument();
    expect(screen.getByText(/^Changed automatically, with no one checking first, .+\.$/)).toBeInTheDocument();
  });

  it('does not ask for calls on behalf of a role that may not read them', async () => {
    permissions = ['incident.read'];
    sources = [source()];
    mount(<DispatchCard incidentId="i1" settings={settings} />);
    expect(await screen.findByText('Started from a message of Example CAD.')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /undo it/ })).toBeNull();
    expect(search).not.toHaveBeenCalled();
  });
});
