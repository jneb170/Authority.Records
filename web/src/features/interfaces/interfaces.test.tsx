// The interface screens with the router and the API replaced: what each shows for each status and permission, that a
// change asks first and sends the version on screen, and that a refusal is told in the server's words.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Connection, ConnectionActivity, MappingVersion } from './api';
import type { ConnectionKeys } from './connectionKeys';
import { aCadConnection, aConnection, cadFile, loopback, mapping, signed, traffic } from './testConnection';

const navigate = vi.fn(() => Promise.resolve());
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, className }: { children: ReactNode; className?: string }) => (
    <a href="/app/x" className={className}>
      {children}
    </a>
  ),
  useNavigate: () => navigate,
  useBlocker: () => ({ status: 'idle' }),
}));

const everything = ['interface.read', 'interface.configure', 'interface.activate'];
let permissions: string[] = everything;
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', hotkeys: [] } }),
}));

let connection: Connection;
let activity: ConnectionActivity[] = [];
let mappings: MappingVersion[] = [];
let mappingsFail = false;
let connectionFails: unknown;
const changeStatus = vi.fn();
const createConnection = vi.fn();
const recordAgreement = vi.fn();
const renameConnection = vi.fn();
const setAutomaticAcceptance = vi.fn();
vi.mock('./api', async (original) => {
  const real = await original<typeof import('./api')>();
  const answers = (queryKey: readonly unknown[], answer: () => unknown) => ({
    queryKey,
    queryFn: () => Promise.resolve(answer()),
  });
  return {
    ...real,
    connectorsQuery: answers(real.interfaceKeys.connectors, () => [loopback, cadFile]),
    activityQuery: answers(real.interfaceKeys.activity, () => activity),
    connectionsQuery: (retired: boolean) =>
      answers(real.interfaceKeys.list(retired), () => [{ ...connection, connectorName: connection.connector?.name }]),
    connectionQuery: (id: string) => ({
      queryKey: real.interfaceKeys.detail(id),
      queryFn: () => (connectionFails ? Promise.reject(connectionFails) : Promise.resolve(connection)),
    }),
    historyQuery: (id: string) =>
      answers(real.interfaceKeys.history(id), () => [
        {
          changedAtUtc: '2026-12-01T15:00:00Z',
          changedBy: 'Ada Admin',
          changedByUserId: 'u1',
          kind: 'Created',
          summary: 'Set up as “Practice”',
        },
      ]),
    mappingsQuery: (id: string) => ({
      queryKey: real.interfaceKeys.mappings(id),
      queryFn: () => (mappingsFail ? Promise.reject(new Error('unread')) : Promise.resolve(mappings)),
    }),
    changeStatus: (...args: unknown[]) => changeStatus(...args) as unknown,
    createConnection: (...args: unknown[]) => createConnection(...args) as unknown,
    recordAgreement: (...args: unknown[]) => recordAgreement(...args) as unknown,
    renameConnection: (...args: unknown[]) => renameConnection(...args) as unknown,
    setAutomaticAcceptance: (...args: unknown[]) => setAutomaticAcceptance(...args) as unknown,
  };
});

let keys: ConnectionKeys;
vi.mock('./connectionKeys', async (original) => ({
  ...(await original<typeof import('./connectionKeys')>()),
  connectionKeysQuery: (id: string) => ({ queryKey: ['keys', id], queryFn: () => Promise.resolve(keys) }),
}));

const { InterfacesScreen } = await import('./InterfacesScreen');
const { CatalogScreen } = await import('./CatalogScreen');
const { ConnectionScreen } = await import('./ConnectionScreen');
const { ApiProblem } = await import('../../api/problems');

function mount(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
}

async function open(change: Connection) {
  connection = change;
  const view = mount(<ConnectionScreen connectionId={change.id} />);
  await screen.findByRole('heading', { level: 1, name: change.name });
  return view;
}

const step = (name: RegExp) => screen.getByRole('heading', { level: 3, name }).closest('li') as HTMLElement;

beforeEach(() => {
  permissions = everything;
  connection = aConnection();
  activity = [traffic()];
  mappings = [];
  mappingsFail = false;
  connectionFails = undefined;
  keys = { takesKeys: true, canMake: ['Test'], keys: [] };
  vi.clearAllMocks();
});

describe('Interfaces', () => {
  it('lists each connection with its status in words, its traffic and what needs a person', async () => {
    connection = aConnection({ status: 'Test', agreementReviewIsDue: true });
    activity = [traffic({ lastMessageUtc: '2026-12-01T15:00:00Z', today: 3, held: 2 })];
    const { container } = mount(<InterfacesScreen includeRetired={false} />);
    const table = await screen.findByRole('grid', { name: 'Connections' });
    expect(await within(table).findByText('Testing')).toBeInTheDocument();
    expect(await within(table).findByText('3 test')).toBeInTheDocument();
    expect(within(table).getByText('Agreement review overdue')).toBeInTheDocument();
    expect(within(table).getByText('2 messages held')).toBeInTheDocument();
    expect(within(table).getByText('Practice connection (both ways)')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('offers a reader the catalog, never adding a connection', async () => {
    permissions = ['interface.read'];
    mount(<InterfacesScreen includeRetired={false} />);
    expect(await screen.findByText('See the connectors')).toBeInTheDocument();
    expect(screen.queryByText('Add a connection')).toBeNull();
  });
});

describe('the catalog', () => {
  it('groups connectors by job, says which way data goes, and shows the rest as planned', async () => {
    const { container } = mount(<CatalogScreen />);
    const dispatch = await screen.findByRole('region', { name: 'Dispatch (CAD)' });
    expect(within(dispatch).getByText(/from the other system into Authority Records/)).toBeInTheDocument();
    expect(within(dispatch).getByText('Not set up')).toBeInTheDocument();
    const planned = screen.getByRole('region', { name: 'Planned' });
    expect(within(planned).getByRole('heading', { name: 'Jail' })).toBeInTheDocument();
    expect(within(planned).queryByRole('heading', { name: 'Dispatch (CAD)' })).toBeNull();
    expect(within(planned).queryByRole('button')).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks for a name, makes the connection and opens it', async () => {
    createConnection.mockResolvedValue(aConnection({ id: 'made' }));
    mount(<CatalogScreen />);
    await userEvent.click(await screen.findByRole('button', { name: 'Set up Practice connection' }));
    const dialog = await screen.findByRole('dialog', { name: 'Set up Practice connection' });
    const name = within(dialog).getByRole('textbox', { name: /Name/ });
    await userEvent.clear(name);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Set up' }));
    expect(await within(dialog).findByText('Give the connection a name.')).toBeInTheDocument();
    expect(createConnection).not.toHaveBeenCalled();
    await userEvent.type(name, ' Practice ');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Set up' }));
    expect(createConnection).toHaveBeenCalledWith('loopback-practice', 'Practice');
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith(expect.objectContaining({ params: { connectionId: 'made' } })),
    );
  });

  it('offers a reader nothing to set up', async () => {
    permissions = ['interface.read'];
    mount(<CatalogScreen />);
    await screen.findByRole('region', { name: 'Practice' });
    expect(screen.queryByRole('button')).toBeNull();
  });
});

describe('a connection', () => {
  it('says it is in test mode while in set-up, and starts testing with the version on screen', async () => {
    const { container } = await open(aConnection());
    expect(screen.getByText('Nothing here reaches live records.')).toBeInTheDocument();
    expect(within(step(/Put it in test/)).getByText('Next')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Turn on' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);

    connection = aConnection({ status: 'Test', version: 2 });
    changeStatus.mockResolvedValue(connection);
    await userEvent.click(screen.getByRole('button', { name: 'Start testing' }));
    expect(changeStatus).toHaveBeenCalledWith(connection.id, 'start-testing', 1);
    expect(await screen.findByText(/is in test\. Its messages add nothing/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Turn on' })).toBeInTheDocument();
  });

  it('asks before turning on, and leaves test mode behind', async () => {
    await open(aConnection({ status: 'Test' }));
    await userEvent.click(screen.getByRole('button', { name: 'Turn on' }));
    let question = await screen.findByRole('alertdialog', { name: 'Turn on Practice?' });
    await userEvent.click(within(question).getByRole('button', { name: 'Leave it off' }));
    expect(changeStatus).not.toHaveBeenCalled();

    changeStatus.mockResolvedValue(aConnection({ status: 'Live', version: 2 }));
    await userEvent.click(screen.getByRole('button', { name: 'Turn on' }));
    question = await screen.findByRole('alertdialog', { name: 'Turn on Practice?' });
    await userEvent.click(within(question).getByRole('button', { name: 'Turn on' }));
    expect(changeStatus).toHaveBeenCalledWith(connection.id, 'activate', 1);
    expect(await screen.findByText('Practice is on.')).toBeInTheDocument();
    expect(screen.queryByText('Nothing here reaches live records.')).toBeNull();
  });

  const accepts = 'Accept incoming data automatically';

  it('asks before what it brings is accepted by itself, and not before a person checks it again', async () => {
    const { container } = await open(aCadConnection({ status: 'Live', version: 3 }));
    const section = screen.getByRole('region', { name: 'Incoming data' });
    expect(within(section).getByRole('checkbox', { name: accepts })).not.toBeChecked();
    expect(section).toHaveTextContent('Now a person accepts or rejects each correction in Incoming review');
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(screen.getByRole('checkbox', { name: accepts }));
    let question = await screen.findByRole('alertdialog', { name: 'Accept what County dispatch brings automatically?' });
    expect(question).toHaveTextContent('No report is approved by this.');
    await userEvent.click(within(question).getByRole('button', { name: 'Keep a person checking' }));
    expect(setAutomaticAcceptance).not.toHaveBeenCalled();
    expect(screen.getByRole('checkbox', { name: accepts })).not.toBeChecked();

    const on = aCadConnection({ status: 'Live', version: 4, acceptsAutomatically: true });
    setAutomaticAcceptance.mockResolvedValue(on);
    await userEvent.click(screen.getByRole('checkbox', { name: accepts }));
    question = await screen.findByRole('alertdialog');
    connection = on;
    await userEvent.click(within(question).getByRole('button', { name: 'Accept automatically' }));
    expect(setAutomaticAcceptance).toHaveBeenCalledExactlyOnceWith(on.id, true, 3);
    expect(await screen.findByText('What it brings is now accepted automatically.')).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: accepts })).toBeChecked();
    expect(section).toHaveTextContent('still waits for a person: a corrected address');

    connection = aCadConnection({ status: 'Live', version: 5 });
    setAutomaticAcceptance.mockResolvedValue(connection);
    await userEvent.click(screen.getByRole('checkbox', { name: accepts }));
    expect(setAutomaticAcceptance).toHaveBeenLastCalledWith(on.id, false, 4);
    expect(await screen.findByText('What it brings is no longer accepted automatically.')).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('shows whether it accepts by itself to one who may not change it, and nothing where nothing comes in', async () => {
    permissions = ['interface.read', 'interface.configure'];
    const view = await open(aCadConnection({ status: 'Live', acceptsAutomatically: true }));
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(screen.getByRole('region', { name: 'Incoming data' })).toHaveTextContent('Accepted automatically');
    view.unmount();

    permissions = everything;
    const retired = await open(aCadConnection({ status: 'Retired' }));
    expect(screen.queryByRole('region', { name: 'Incoming data' })).toBeNull();
    retired.unmount();
    await open(aConnection({ status: 'Live' }));
    expect(screen.queryByRole('region', { name: 'Incoming data' })).toBeNull();
  });

  it('has a live connection paused first where a second person puts changes live, but turns it off at once', async () => {
    const view = await open(aCadConnection({ status: 'Live', secondPersonRequired: true }));
    expect(screen.getByRole('checkbox', { name: accepts })).toBeDisabled();
    expect(screen.getByText(/Pause the connection to turn this on/)).toBeInTheDocument();
    view.unmount();
    await open(aCadConnection({ status: 'Live', secondPersonRequired: true, acceptsAutomatically: true }));
    expect(screen.getByRole('checkbox', { name: accepts })).toBeEnabled();
  });

  it('can still be turned off where this server no longer knows what the connection brings', async () => {
    await open(aCadConnection({ status: 'Live', canAcceptAutomatically: false, acceptsAutomatically: true }));
    expect(screen.getByRole('checkbox', { name: accepts })).toBeEnabled();
  });

  it('says what turning it on means where what it brings is accepted by itself', async () => {
    await open(aCadConnection({ status: 'Paused', beforeLive: [], acceptsAutomatically: true }));
    await userEvent.click(screen.getByRole('button', { name: 'Turn on' }));
    const question = await screen.findByRole('alertdialog', { name: 'Turn on County dispatch?' });
    expect(question).toHaveTextContent('drafts are started and reports corrected with no one checking first');
    expect(question).not.toHaveTextContent('until a person accepts it');
  });

  it('shows a refusal in the server’s words and reads the connection again', async () => {
    await open(aConnection({ status: 'Live', version: 4 }));
    const refused = new ApiProblem(409, {
      status: 409,
      code: 'concurrency',
      title: 'Conflict',
      detail: 'Someone else changed this connection. Read it again.',
    });
    changeStatus.mockRejectedValue(refused);
    connection = aConnection({ status: 'Paused', version: 5 });
    await userEvent.click(screen.getByRole('button', { name: 'Pause' }));
    const question = await screen.findByRole('alertdialog', { name: 'Pause Practice?' });
    await userEvent.click(within(question).getByRole('button', { name: 'Pause' }));
    expect(await screen.findByText('Someone saved this record meanwhile')).toBeInTheDocument();
    expect(screen.getByText(/Someone else changed this connection\. Read it again\./)).toBeInTheDocument();
    expect(await screen.findByText('Paused')).toBeInTheDocument();
  });

  /** Someone else's change, read when the user comes back to the window. */
  async function changedMeanwhile(change: Connection) {
    connection = change;
    act(() => void window.dispatchEvent(new Event('visibilitychange')));
    await screen.findByRole('heading', { level: 1, name: change.name, hidden: true });
  }

  it('renames and answers a question at the version they were opened on, not one read meanwhile', async () => {
    renameConnection.mockRejectedValue(new ApiProblem(409, { status: 409, code: 'conflict', title: 'Changed.' }));
    changeStatus.mockRejectedValue(new ApiProblem(409, { status: 409, code: 'conflict', title: 'Changed.' }));
    await open(aConnection({ status: 'Live', version: 4 }));

    await userEvent.click(screen.getByRole('button', { name: 'Rename' }));
    const dialog = await screen.findByRole('dialog');
    await changedMeanwhile(aConnection({ status: 'Live', version: 5, name: 'Theirs' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Rename' }));
    expect(renameConnection).toHaveBeenCalledWith(connection.id, 'Practice', 4);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));

    await userEvent.click(await screen.findByRole('button', { name: 'Pause' }));
    const question = await screen.findByRole('alertdialog');
    await changedMeanwhile(aConnection({ status: 'Live', version: 6, name: 'Theirs again' }));
    await userEvent.click(within(question).getByRole('button', { name: 'Pause' }));
    expect(changeStatus).toHaveBeenCalledWith(connection.id, 'pause', 5);
  });

  it('puts the focus on what became of a change of status, whose button is gone', async () => {
    await open(aConnection());
    connection = aConnection({ status: 'Test', version: 2 });
    changeStatus.mockResolvedValue(connection);
    await userEvent.click(screen.getByRole('button', { name: 'Start testing' }));
    const said = await screen.findByText(/is in test\. Its messages add nothing/);
    await waitFor(() => expect(said.closest('[tabindex="-1"]')).toHaveFocus());

    changeStatus.mockRejectedValue(new ApiProblem(409, { status: 409, code: 'conflict', title: 'Changed.' }));
    await userEvent.click(screen.getByRole('button', { name: 'Turn on' }));
    const question = await screen.findByRole('alertdialog');
    await userEvent.click(within(question).getByRole('button', { name: 'Turn on' }));
    const refused = await screen.findByText(/Could not turn it on/);
    await waitFor(() => expect(refused.closest('[tabindex="-1"]')).toHaveFocus());
  });

  it('says what becomes of waiting and held messages by the connection’s status', async () => {
    const { unmount } = await open(aConnection({ status: 'Paused' }));
    expect(await screen.findByText('go on once it is turned on')).toBeInTheDocument();
    unmount();
    await open(aConnection({ status: 'Retired' }));
    expect(await screen.findAllByText('will not be applied')).toHaveLength(3);
    expect(screen.queryByText('need a person')).toBeNull();
  });

  it('says what is still to do before a mapped connection can be tested or turned on', async () => {
    await open(aCadConnection());
    expect(within(step(/Record the agreement/)).getByText(/the other party, the date signed/)).toBeInTheDocument();
    expect(
      await within(step(/Match their fields/)).findByText('Call for service: not matched yet'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Start testing' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Record an agreement' })).toBeInTheDocument();
  });

  it('offers a reader nothing to change', async () => {
    permissions = ['interface.read'];
    await open(aConnection({ status: 'Test' }));
    await screen.findByText('Set up as “Practice”');
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('keeps the switch from one who may only configure', async () => {
    permissions = ['interface.read', 'interface.configure'];
    await open(aConnection({ status: 'Live' }));
    expect(screen.getByRole('button', { name: 'Rename' })).toBeInTheDocument();
    for (const name of ['Pause', 'Retire', 'Turn on']) expect(screen.queryByRole('button', { name })).toBeNull();
  });

  it('warns of an overdue review, and shows a retired connection its history but no steps', async () => {
    mappings = [mapping()];
    const { unmount } = await open(
      aCadConnection({ status: 'Live', agreement: signed, agreementMissing: [], agreementReviewIsDue: true }),
    );
    expect(screen.getByText('The agreement was due for review on Jan 5, 2028')).toBeInTheDocument();
    unmount();

    await open(aConnection({ status: 'Retired' }));
    expect(await screen.findByText('Set up as “Practice”')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Set-up' })).toBeNull();
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.queryByText(/Who sees the calls/)).toBeNull();
  });

  it('says that a live key is about to stop, and that one has', async () => {
    activity = [traffic({ testMode: false, keyEndsUtc: '2120-01-02T18:00:00' })];
    const { unmount } = await open(aConnection({ status: 'Live' }));
    expect(await screen.findByText('Its live key stops on Jan 2, 2120')).toBeInTheDocument();
    unmount();
    activity = [traffic({ testMode: false, keyEndsUtc: '2020-01-02T18:00:00' })];
    await open(aConnection({ status: 'Live' }));
    expect(await screen.findByText('Its live key stopped on Jan 2, 2020')).toBeInTheDocument();
    expect(
      await within(step(/Give the other system its key/)).findByText(/nothing they send is let in/),
    ).toBeInTheDocument();
  });

  it('says that a signing secret is about to expire, and that one has', async () => {
    activity = [traffic({ testMode: false, secretEndsUtc: '2120-01-02T18:00:00' })];
    const { unmount } = await open(aConnection({ status: 'Live' }));
    expect(await screen.findByText('Its signing secret expires on Jan 2, 2120')).toBeInTheDocument();
    expect(screen.getByText(/From then on nothing is sent to Practice/)).toBeInTheDocument();
    unmount();
    activity = [traffic({ testMode: false, secretEndsUtc: '2020-01-02T18:00:00' })];
    await open(aConnection({ status: 'Live' }));
    expect(await screen.findByText('Its signing secret expired on Jan 2, 2020')).toBeInTheDocument();
  });

  it('leads a retired connection that brought calls to its codes, and one that brought none nowhere', async () => {
    const { unmount } = await open(aCadConnection({ status: 'Retired' }));
    expect(screen.getByText(/Who sees the calls it brought/)).toContainElement(
      screen.getByRole('link', { name: 'Match codes' }),
    );
    unmount();
    const testItems = { ...cadFile, messageTypes: [{ ...cadFile.messageTypes[0], key: 'test-item' }] };
    await open(aCadConnection({ status: 'Retired', connector: testItems as typeof cadFile }));
    expect(screen.queryByText(/Who sees the calls/)).toBeNull();
  });

  it('says the connection was not found', async () => {
    connectionFails = new ApiProblem(404, { status: 404, code: 'not-found', title: 'Not found' });
    mount(<ConnectionScreen connectionId="x" />);
    expect(await screen.findByRole('heading', { name: 'Connection not found' })).toBeInTheDocument();
  });

  it('says a connection that is on must keep its agreement complete, and leads to the screen of each step', async () => {
    mappings = [mapping()];
    activity = [traffic({ testMode: false, codesToAnswer: 2 })];
    await open(aCadConnection({ status: 'Live', agreement: signed, agreementMissing: [], beforeLive: [] }));
    const codes = step(/Match their codes/);
    expect(await within(codes).findByText(/2 codes have no answer/)).toBeInTheDocument();
    expect(within(codes).getByRole('link', { name: 'Match codes' })).toBeInTheDocument();
    const fields = step(/Match their fields/);
    expect(within(fields).getByRole('link', { name: /fields/ })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Change the agreement' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/must stay complete/)).toBeInTheDocument();
    expect(within(dialog).queryByText(/leave a part for later/)).toBeNull();
  });

  it('never calls a step to do while what says so could not be read', async () => {
    mappingsFail = true;
    activity = [traffic({ testMode: false })];
    await open(aCadConnection({ status: 'Live', agreement: signed, agreementMissing: [], beforeLive: [] }));
    expect(await screen.findByText('Could not load the field matching')).toBeInTheDocument();
    for (const name of [/Match their fields/, /Match their codes/]) {
      expect(within(step(name)).getByText('Not known yet')).toBeInTheDocument();
    }
    expect(within(step(/Turn it on/)).getByText('Done')).toBeInTheDocument();
    expect(screen.queryByText(/steps done/)).toBeNull();
    expect(screen.queryByText('Next')).toBeNull();
  });

  it('records the agreement with the version on screen', async () => {
    await open(aCadConnection({ version: 7 }));
    recordAgreement.mockResolvedValue(aCadConnection({ version: 8, agreement: signed, agreementMissing: [] }));
    await userEvent.click(screen.getByRole('button', { name: 'Record an agreement' }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Other party(?!’)/ }), 'Collin County dispatch');
    expect((await axe(dialog)).violations).toEqual([]);
    await userEvent.click(within(dialog).getByRole('button', { name: /Record|Save/ }));
    await waitFor(() =>
      expect(recordAgreement).toHaveBeenCalledWith(
        connection.id,
        expect.objectContaining({ otherParty: 'Collin County dispatch', expectedVersion: 7 }),
      ),
    );
    expect(await screen.findByText('The agreement is recorded.')).toBeInTheDocument();
  });
});
