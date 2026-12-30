// The interface screens with the router and the API replaced: what each shows for each status and permission, that a
// change asks first and sends the version on screen, and that a refusal is told in the server's words.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { unsavedChanges } from '../../components/useUnsavedGuard';
import type { Acceptance, Connection, ConnectionActivity, MappingVersion } from './api';
import type { AcceptanceBatch } from './batches';
import type { ConnectionKeys } from './connectionKeys';
import {
  aBatch,
  aCadConnection,
  aConnection,
  anAcceptance,
  aStop,
  theFileRule,
  theLimits,
  cadFile,
  correctionRule,
  draftRule,
  loopback,
  mapping,
  signed,
  timeOption,
  traffic,
} from './testConnection';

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
let acceptance: Acceptance;
let acceptanceProblem: Error | undefined;
let activity: ConnectionActivity[] = [];
let mappings: MappingVersion[] = [];
let mappingsFail = false;
let connectionFails: unknown;
const changeStatus = vi.fn();
const createConnection = vi.fn();
const recordAgreement = vi.fn();
const renameConnection = vi.fn();
const setAcceptance = vi.fn();
const confirmAcceptance = vi.fn();
const takeBackAcceptanceProposal = vi.fn();
const putAwayAcceptanceNote = vi.fn();
const setAcceptanceLimits = vi.fn();
const confirmAcceptanceLimits = vi.fn();
const takeBackAcceptanceLimits = vi.fn();
const resumeAcceptance = vi.fn();
const setFileRule = vi.fn();
const confirmFileRule = vi.fn();
const takeBackFileRule = vi.fn();
let batches: AcceptanceBatch[] = [];
vi.mock('./batches', async (original) => ({
  ...(await original<typeof import('./batches')>()),
  acceptanceBatchesQuery: (id: string) => ({
    queryKey: ['interfaces', 'connection', id, 'acceptance-batches'],
    queryFn: () => Promise.resolve(batches),
  }),
}));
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
    acceptanceQuery: (id: string) => ({
      queryKey: real.interfaceKeys.acceptance(id),
      queryFn: () => (acceptanceProblem ? Promise.reject(acceptanceProblem) : Promise.resolve(acceptance)),
    }),
    setAcceptance: (...args: unknown[]) => setAcceptance(...args) as unknown,
    confirmAcceptance: (...args: unknown[]) => confirmAcceptance(...args) as unknown,
    takeBackAcceptanceProposal: (...args: unknown[]) => takeBackAcceptanceProposal(...args) as unknown,
    putAwayAcceptanceNote: (...args: unknown[]) => putAwayAcceptanceNote(...args) as unknown,
    setAcceptanceLimits: (...args: unknown[]) => setAcceptanceLimits(...args) as unknown,
    confirmAcceptanceLimits: (...args: unknown[]) => confirmAcceptanceLimits(...args) as unknown,
    takeBackAcceptanceLimits: (...args: unknown[]) => takeBackAcceptanceLimits(...args) as unknown,
    resumeAcceptance: (...args: unknown[]) => resumeAcceptance(...args) as unknown,
    setFileRule: (...args: unknown[]) => setFileRule(...args) as unknown,
    confirmFileRule: (...args: unknown[]) => confirmFileRule(...args) as unknown,
    takeBackFileRule: (...args: unknown[]) => takeBackFileRule(...args) as unknown,
    secondPersonQuery: answers(real.interfaceKeys.secondPerson, () => ({ required: false, endProposal: null })),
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
  acceptance = anAcceptance();
  acceptanceProblem = undefined;
  activity = [traffic()];
  batches = [];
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

  const drafts = 'Draft reports from calls';
  const corrections = 'Dispatch’s corrections to reports';
  const incoming = () => screen.findByRole('region', { name: 'Incoming data' });

  it('lists each kind of incoming data, and asks before clean ones are accepted with no one checking', async () => {
    acceptance = anAcceptance({ kinds: [draftRule(), correctionRule()] });
    const { container } = await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    expect(section).toHaveTextContent('Nothing is accepted automatically');
    expect(within(section).getAllByText('Off: a person decides each one')).toHaveLength(2);
    expect(within(section).queryByRole('button', { name: /^Turn off/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(within(section).getByRole('button', { name: `Turn on ${drafts}` }));
    let question = await screen.findByRole('alertdialog', {
      name: 'Accept draft reports from calls from County dispatch automatically?',
    });
    expect(question).toHaveTextContent('No report is approved by this.');
    await userEvent.click(within(question).getByRole('button', { name: 'Keep a person checking' }));
    expect(setAcceptance).not.toHaveBeenCalled();

    const on = anAcceptance({
      kinds: [
        draftRule({ position: 'On', revision: 1, changedBy: 'Ada Admin', changedAtUtc: '2026-12-20T15:00:00Z' }),
        correctionRule(),
      ],
    });
    setAcceptance.mockResolvedValue({ acceptance: on, outcome: 'Set' });
    await userEvent.click(within(section).getByRole('button', { name: `Turn on ${drafts}` }));
    question = await screen.findByRole('alertdialog');
    acceptance = on;
    await userEvent.click(within(question).getByRole('button', { name: 'Accept automatically' }));
    expect(setAcceptance).toHaveBeenCalledExactlyOnceWith(connection.id, 'report-draft', 'On', 0, undefined);
    expect(await screen.findByText(`${drafts} is on.`)).toBeInTheDocument();
    expect(await within(section).findByText('On: clean ones are accepted automatically')).toBeInTheDocument();
    expect(section).toHaveTextContent(/Set by Ada Admin on .*09:00/);
    expect(section).toHaveTextContent('still waits for a person, with the reason');
    expect(section).not.toHaveTextContent('Nothing is accepted automatically');

    // Back to a person takes no question.
    acceptance = anAcceptance({ kinds: [draftRule({ revision: 2 }), correctionRule()] });
    setAcceptance.mockResolvedValue({ acceptance, outcome: 'Set' });
    await userEvent.click(within(section).getByRole('button', { name: `Turn off ${drafts}` }));
    expect(setAcceptance).toHaveBeenLastCalledWith(connection.id, 'report-draft', 'Off', 1, undefined);
    expect(await screen.findByText(`${drafts} is off.`)).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('saves how far a corrected time may move the report’s, within the kind’s bounds', async () => {
    acceptance = anAcceptance({ kinds: [correctionRule({ position: 'On', revision: 3 })] });
    await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    const box = within(section).getByRole('textbox', { name: 'Largest change of a time (hours)' });
    expect(box).toHaveValue('24');
    const save = within(section).getByRole('button', { name: 'Save' });
    expect(save).toBeDisabled();

    await userEvent.clear(box);
    await userEvent.type(box, '100');
    expect(within(section).getByText('Enter a whole number from 1 to 72.')).toBeInTheDocument();
    expect(save).toBeDisabled();

    await userEvent.clear(box);
    await userEvent.type(box, '48');
    expect(unsavedChanges.any()).toBe(true);
    acceptance = anAcceptance({ kinds: [correctionRule({ position: 'On', revision: 4, options: [timeOption(48)] })] });
    setAcceptance.mockResolvedValue({ acceptance, outcome: 'Set' });
    await userEvent.type(box, '{Enter}');
    expect(setAcceptance).toHaveBeenCalledExactlyOnceWith(connection.id, 'report-correction', 'On', 3, {
      'largest-time-change-hours': 48,
    });
    expect(await screen.findByText(`${corrections}: saved.`)).toBeInTheDocument();
    expect(await within(section).findByRole('textbox', { name: 'Largest change of a time (hours)' })).toHaveValue('48');
    expect(unsavedChanges.any()).toBe(false);
  });

  it('turns a kind on with the limit typed beside it, which the question names, and drops nothing typed', async () => {
    acceptance = anAcceptance({ kinds: [correctionRule({ position: 'On', revision: 3 })] });
    await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    const box = () => within(section).getByRole('textbox', { name: 'Largest change of a time (hours)' });
    await userEvent.clear(box());
    await userEvent.type(box(), '6');

    // Turning it off sends nothing of the box, and leaves it as it was typed.
    acceptance = anAcceptance({ kinds: [correctionRule({ position: 'Off', revision: 4 })] });
    setAcceptance.mockResolvedValue({ acceptance, outcome: 'Set' });
    await userEvent.click(within(section).getByRole('button', { name: `Turn off ${corrections}` }));
    expect(setAcceptance).toHaveBeenLastCalledWith(connection.id, 'report-correction', 'Off', 3, undefined);
    const off = await screen.findByText(`${corrections} is off.`);
    // What became of the change takes the focus in a moment, and what is typed before that would go astray.
    await waitFor(() => expect(off.closest('[tabindex="-1"]')).toHaveFocus());
    expect(box()).toHaveValue('6');
    expect(unsavedChanges.any()).toBe(true);

    // One the kind does not take holds the button until it is put right.
    await userEvent.type(box(), '00');
    expect(within(section).getByRole('button', { name: `Turn on ${corrections}` })).toBeDisabled();
    await userEvent.clear(box());
    await userEvent.type(box(), '6');
    await userEvent.click(within(section).getByRole('button', { name: `Turn on ${corrections}` }));
    const question = await screen.findByRole('alertdialog');
    expect(question).toHaveTextContent('Largest change of a time: 6 hours. A larger change waits for a person.');
    expect(question).not.toHaveTextContent('It replaces');
    acceptance = anAcceptance({ kinds: [correctionRule({ position: 'On', revision: 5, options: [timeOption(6)] })] });
    setAcceptance.mockResolvedValue({ acceptance, outcome: 'Set' });
    await userEvent.click(within(question).getByRole('button', { name: 'Accept automatically' }));
    expect(setAcceptance).toHaveBeenLastCalledWith(connection.id, 'report-correction', 'On', 4, {
      'largest-time-change-hours': 6,
    });
    expect(await screen.findByText(`${corrections} is on.`)).toBeInTheDocument();
    expect(box()).toHaveValue('6');
    expect(unsavedChanges.any()).toBe(false);
  });

  it('says that turning a kind on replaces a limit that waits for its second person', async () => {
    acceptance = anAcceptance({
      secondPersonRequired: true,
      kinds: [
        correctionRule({
          revision: 2,
          proposal: {
            position: 'Off',
            options: [timeOption(48)],
            proposedBy: 'Ada Admin',
            proposedByMe: false,
            proposedAtUtc: '2026-12-20T15:00:00Z',
            lapsesUtc: '2026-12-27T15:00:00Z',
            matchingChanged: false,
          },
        }),
      ],
    });
    await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    expect(section).toHaveTextContent('Waiting for a second person: set the largest change of a time 48 hours');
    expect(section).toHaveTextContent('Any other change of this kind made before then replaces it.');
    await userEvent.click(within(section).getByRole('button', { name: `Turn on ${corrections}` }));
    const question = await screen.findByRole('alertdialog');
    expect(question).toHaveTextContent('Largest change of a time: 24 hours.');
    expect(question).toHaveTextContent(
      'It replaces what waits for a second person now: set the largest change of a time 48 hours.',
    );
  });

  const waiting = (change: Partial<NonNullable<ReturnType<typeof draftRule>['proposal']>> = {}) =>
    anAcceptance({
      secondPersonRequired: true,
      kinds: [
        draftRule({
          revision: 2,
          proposal: {
            position: 'On',
            options: [],
            proposedBy: 'Ada Admin',
            proposedByMe: false,
            proposedAtUtc: '2026-12-20T15:00:00Z',
            lapsesUtc: '2026-12-27T15:00:00Z',
            matchingChanged: false,
            ...change,
          },
        }),
      ],
    });

  it('proposes what accepts more where a second person is required, and never has its proposer confirm it', async () => {
    acceptance = anAcceptance({ secondPersonRequired: true, kinds: [draftRule()] });
    const view = await open(aCadConnection({ status: 'Live' }));
    let section = await incoming();
    expect(section).toHaveTextContent('Your agency requires a second person');
    await userEvent.click(within(section).getByRole('button', { name: `Turn on ${drafts}` }));
    const question = await screen.findByRole('alertdialog');
    expect(question).toHaveTextContent('it takes effect when someone else confirms it, within 7 days');
    acceptance = waiting({ proposedByMe: true });
    setAcceptance.mockResolvedValue({ acceptance, outcome: 'Proposed' });
    await userEvent.click(within(question).getByRole('button', { name: 'Propose it' }));
    expect(
      await screen.findByText(`${drafts}: proposed. It takes effect when a second person confirms it.`),
    ).toBeInTheDocument();
    expect(await within(section).findByText('Waiting for a second person: turn it on')).toBeInTheDocument();
    expect(section).toHaveTextContent(/Proposed by Ada Admin on .*09:00/);
    expect(section).toHaveTextContent('You proposed it, so someone else confirms it.');
    expect(within(section).getByText('Off: a person decides each one')).toBeInTheDocument();
    expect(within(section).queryByRole('button', { name: `Confirm ${drafts}` })).toBeNull();
    // It is asked for already: there is only the proposal to take back or confirm.
    expect(within(section).queryByRole('button', { name: `Turn on ${drafts}` })).toBeNull();

    takeBackAcceptanceProposal.mockResolvedValue(
      anAcceptance({ secondPersonRequired: true, kinds: [draftRule({ revision: 3 })] }),
    );
    await userEvent.click(within(section).getByRole('button', { name: `Take back ${drafts}` }));
    expect(takeBackAcceptanceProposal).toHaveBeenCalledExactlyOnceWith(connection.id, 'report-draft', 2);
    expect(await screen.findByText(`${drafts}: what was proposed is taken back.`)).toBeInTheDocument();
    expect(within(section).queryByText(/Waiting for a second person/)).toBeNull();
    expect(within(section).getByRole('button', { name: `Turn on ${drafts}` })).toBeEnabled();
    view.unmount();

    // Someone else reads it and confirms.
    acceptance = waiting();
    const other = await open(aCadConnection({ status: 'Live' }));
    section = await incoming();
    confirmAcceptance.mockResolvedValue(
      anAcceptance({ secondPersonRequired: true, kinds: [draftRule({ position: 'On', revision: 3 })] }),
    );
    await userEvent.click(within(section).getByRole('button', { name: `Confirm ${drafts}` }));
    expect(confirmAcceptance).toHaveBeenCalledExactlyOnceWith(connection.id, 'report-draft', 2);
    expect(await screen.findByText(`${drafts}: confirmed. It is in effect now.`)).toBeInTheDocument();
    expect(await within(section).findByText('On: clean ones are accepted automatically')).toBeInTheDocument();
    other.unmount();

    // A proposal made before the matching changed can only be taken back.
    acceptance = waiting({ matchingChanged: true });
    await open(aCadConnection({ status: 'Live' }));
    section = await incoming();
    expect(section).toHaveTextContent('it can no longer be confirmed');
    expect(within(section).queryByRole('button', { name: `Confirm ${drafts}` })).toBeNull();
    expect(within(section).getByRole('button', { name: `Take back ${drafts}` })).toBeEnabled();
  });

  it('says that acceptance is stopped, and what the upgrade made stricter until someone puts the note away', async () => {
    acceptance = anAcceptance({
      stopped: true,
      stoppedUtc: '2026-12-20T15:00:00Z',
      kinds: [
        draftRule({ position: 'On', revision: 1, carriedOverFrom: 'Checkbox' }),
        correctionRule({ position: 'On', revision: 1 }),
      ],
    });
    const { container } = await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    expect(within(section).getByText('Automatic acceptance is stopped')).toBeInTheDocument();
    expect(section).toHaveTextContent(/Since .*09:00.* nothing this connection brings is accepted automatically/);
    expect(within(section).getByText('Carried over by the upgrade')).toBeInTheDocument();
    expect(section).toHaveTextContent('A correction of a restricted report');
    expect(section).toHaveTextContent('a second draft for one officer at one address within 30 minutes');
    expect(section).toHaveTextContent('moves a time by more than the hours set below');
    expect(section).toHaveTextContent('tried again for as long as your agency has set');
    expect((await axe(container)).violations).toEqual([]);

    acceptance = anAcceptance({
      stopped: true,
      stoppedUtc: '2026-12-20T15:00:00Z',
      kinds: [draftRule({ position: 'On', revision: 2 }), correctionRule({ position: 'On', revision: 1 })],
    });
    putAwayAcceptanceNote.mockResolvedValue(acceptance);
    await userEvent.click(within(section).getByRole('button', { name: 'Put this note away' }));
    expect(putAwayAcceptanceNote).toHaveBeenCalledExactlyOnceWith(connection.id);
    expect(await screen.findByText('The note is put away.')).toBeInTheDocument();
    expect(within(section).queryByText('Carried over by the upgrade')).toBeNull();
  });

  it('says what stopped acceptance and how many wait, and starts it again with a reason', async () => {
    permissions = [...everything, 'interface.review'];
    acceptance = anAcceptance({
      stopped: true,
      stoppedUtc: '2026-12-20T15:00:00Z',
      stop: aStop({
        leftWaiting: 4,
        latest: [
          { suggestionId: 's1', kind: 'NewReport', acceptedUtc: '2026-12-20T14:58:00Z', undone: true },
          { suggestionId: 's2', kind: 'ReportChange', acceptedUtc: '2026-12-20T14:55:00Z', undone: false },
        ],
      }),
      kinds: [draftRule({ position: 'On', revision: 1 })],
    });
    const { container } = await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    expect(section).toHaveTextContent(
      'More changes arrived within an hour than this connection may accept automatically.',
    );
    expect(section).toHaveTextContent('4 that would have been accepted wait there now.');
    // The latest decisions stand beside the stop (A17), for one who may open them.
    expect(
      within(section)
        .getByRole('link', { name: /^Draft report, .*08:58/ })
        .closest('li'),
    ).toHaveTextContent('undone since');
    expect(within(section).getByRole('link', { name: /^Correction of a report, .*08:55/ })).toBeInTheDocument();
    expect(
      within(section).getByRole('link', { name: 'Read all that was accepted in Incoming review' }),
    ).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(within(section).getByRole('button', { name: 'Start again' }));
    const question = await screen.findByRole('alertdialog', { name: 'Start automatic acceptance again?' });
    expect(question).toHaveTextContent('What waited while it was stopped is not accepted by this.');
    // The reason is the person's own statement: none is chosen for them, and without one nothing starts.
    await userEvent.click(within(question).getByRole('button', { name: 'Start again' }));
    expect(question).toHaveTextContent('Choose why it is started again.');
    expect(resumeAcceptance).not.toHaveBeenCalled();
    await userEvent.click(within(question).getByRole('button', { name: /Why it is started again/ }));
    await userEvent.click(
      await screen.findByRole('option', { name: 'That much data was expected, and what was accepted is right' }),
    );
    expect(question).not.toHaveTextContent('Choose why it is started again.');
    const left = aBatch({ origin: 'StartedAgain', size: 4, reports: 4, corrections: 0, forAPerson: 0 });
    batches = [left];
    resumeAcceptance.mockResolvedValue({
      acceptance: anAcceptance({ kinds: [draftRule({ position: 'On', revision: 1 })] }),
      batch: left,
    });
    await userEvent.click(within(question).getByRole('button', { name: 'Start again' }));
    expect(resumeAcceptance).toHaveBeenCalledExactlyOnceWith(connection.id, 'VolumeWasRight');
    expect(
      await screen.findByText(/Automatic acceptance is started again\. What waited is listed/),
    ).toBeInTheDocument();
    // What the stop left is one batch, whose count they confirm or leave.
    expect(await within(section).findByRole('button', { name: 'Accept 4 draft reports' })).toBeInTheDocument();
    expect(within(section).queryByText('Automatic acceptance is stopped')).toBeNull();
  });

  it('says before starting again that a new version of the matching was put live since the stop', async () => {
    acceptance = anAcceptance({
      stopped: true,
      stoppedUtc: '2026-12-20T15:00:00Z',
      stop: aStop({ matchingChangedSince: true }),
      kinds: [draftRule({ position: 'On', revision: 1 })],
    });
    await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    expect(section).toHaveTextContent('A new version of its field matching was put live since.');
    await userEvent.click(within(section).getByRole('button', { name: 'Start again' }));
    expect(await screen.findByRole('alertdialog', { name: 'Start automatic acceptance again?' })).toHaveTextContent(
      'A new version of its field matching was put live since it stopped. A new version can shift a field',
    );
  });

  it('does not offer to start again while the agreement is due for review, or to one who may not', async () => {
    acceptance = anAcceptance({
      stopped: true,
      stoppedUtc: '2026-12-20T15:00:00Z',
      stop: aStop({ reason: 'AgreementDue', agreementDue: true, agreementReviewDue: '2026-12-01' }),
      kinds: [draftRule({ position: 'On', revision: 1 })],
    });
    let view = await open(aCadConnection({ status: 'Live' }));
    let section = await incoming();
    expect(section).toHaveTextContent('The review date of the agreement this connection runs under has passed.');
    expect(section).toHaveTextContent('Record the agreement’s review and its next date under Agreement.');
    expect(within(section).queryByRole('button', { name: 'Start again' })).toBeNull();
    view.unmount();

    permissions = ['interface.read', 'interface.configure'];
    acceptance = anAcceptance({ stopped: true, stop: aStop(), kinds: [draftRule({ position: 'On', revision: 1 })] });
    view = await open(aCadConnection({ status: 'Live' }));
    section = await incoming();
    expect(within(section).queryByRole('button', { name: 'Start again' })).toBeNull();
    // Nor to go to a queue they may not open.
    expect(within(section).queryByRole('link', { name: /Incoming review/ })).toBeNull();
    // The limits are read, not set.
    expect(section).toHaveTextContent('More than 30 automatic changes in an hour, or 3 of the latest 20');
    expect(within(section).queryByRole('button', { name: 'Save the limits' })).toBeNull();
    view.unmount();
  });

  it('puts a kind on trial at once, and keeps the limits out of the way until something is tried or on', async () => {
    acceptance = anAcceptance({ kinds: [draftRule()] });
    await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    expect(within(section).queryByRole('heading', { name: 'When acceptance stops by itself' })).toBeNull();

    acceptance = anAcceptance({ kinds: [draftRule({ position: 'Trial', revision: 1 })] });
    setAcceptance.mockResolvedValue({ acceptance, outcome: 'Set' });
    await userEvent.click(within(section).getByRole('button', { name: `Try it first: ${drafts}` }));
    // No question is asked: a trial accepts nothing.
    expect(setAcceptance).toHaveBeenCalledExactlyOnceWith(connection.id, 'report-draft', 'Trial', 0, undefined);
    expect(await screen.findByText(`${drafts} is on trial.`)).toBeInTheDocument();
    expect(section).toHaveTextContent('On trial: decided, and left for a person');
    expect(section).toHaveTextContent('Incoming review does not show what was decided');
    expect(within(section).getByRole('heading', { name: 'When acceptance stops by itself' })).toBeInTheDocument();
    expect(within(section).getByRole('button', { name: `Turn on ${drafts}` })).toBeEnabled();
    expect(within(section).getByRole('button', { name: `Turn off ${drafts}` })).toBeEnabled();
  });

  it('saves the limits, proposes a higher one where a second person is required, and lets another confirm it', async () => {
    acceptance = anAcceptance({ secondPersonRequired: true, kinds: [draftRule({ position: 'On', revision: 1 })] });
    const { container } = await open(aCadConnection({ status: 'Live' }));
    let section = await incoming();
    const hourly = within(section).getByRole('textbox', { name: /Most automatic changes in an hour/ });
    const save = () => within(section).getByRole('button', { name: /the limits$/ });
    expect(save()).toBeDisabled();
    await userEvent.clear(hourly);
    await userEvent.type(hourly, '1001');
    expect(section).toHaveTextContent('Enter a whole number from 5 to 1,000.');
    expect(save()).toBeDisabled();
    await userEvent.clear(hourly);
    await userEvent.type(hourly, '200');
    expect(section).toHaveTextContent('A higher limit waits for a second person. A lower one holds at once.');
    expect((await axe(container)).violations).toEqual([]);

    const proposal = {
      hourlyLimit: 200,
      overruledLimit: 3,
      proposedBy: 'Ada Admin',
      proposedByMe: true,
      proposedAtUtc: '2026-12-20T15:00:00Z',
      lapsesUtc: '2026-12-27T15:00:00Z',
    };
    acceptance = anAcceptance({
      secondPersonRequired: true,
      kinds: [draftRule({ position: 'On', revision: 1 })],
      limits: theLimits({ revision: 1, proposal }),
    });
    setAcceptanceLimits.mockResolvedValue({ acceptance, outcome: 'Proposed' });
    await userEvent.click(within(section).getByRole('button', { name: 'Propose the limits' }));
    expect(setAcceptanceLimits).toHaveBeenCalledExactlyOnceWith(connection.id, 200, 3, 0);
    expect(await screen.findByText(/The limits are proposed/)).toBeInTheDocument();
    expect(section).toHaveTextContent('Waiting for a second person: more than 200 in an hour, or 3 of the latest 20');
    expect(section).toHaveTextContent('You proposed them, so someone else confirms them.');
    // The proposer takes it back and cannot confirm it.
    expect(within(section).queryByRole('button', { name: 'Confirm the limits' })).toBeNull();
    expect(within(section).getByRole('button', { name: 'Take back the limits' })).toBeEnabled();

    // Someone else reads the same proposal and confirms it.
    cleanup();
    acceptance = anAcceptance({
      secondPersonRequired: true,
      kinds: [draftRule({ position: 'On', revision: 1 })],
      limits: theLimits({ revision: 1, proposal: { ...proposal, proposedByMe: false } }),
    });
    await open(aCadConnection({ status: 'Live' }));
    section = await incoming();
    const confirmed = anAcceptance({
      secondPersonRequired: true,
      kinds: [draftRule({ position: 'On', revision: 1 })],
      limits: theLimits({ revision: 2, hourlyLimit: 200 }),
    });
    confirmAcceptanceLimits.mockResolvedValue(confirmed);
    await userEvent.click(within(section).getByRole('button', { name: 'Confirm the limits' }));
    expect(confirmAcceptanceLimits).toHaveBeenCalledExactlyOnceWith(connection.id, 1);
    expect(await screen.findByText(/The limits are confirmed/)).toBeInTheDocument();
    expect(within(section).getByRole('textbox', { name: /Most automatic changes in an hour/ })).toHaveValue('200');
  });

  it('sets how large a file may be unasked, and says the last week in three numbers', async () => {
    acceptance = anAcceptance({
      kinds: [draftRule({ position: 'On', revision: 1 })],
      files: theFileRule({ revision: 2 }),
      week: { fromUtc: '2026-12-22T15:00:00Z', accepted: 1204, leftToPerson: 31, undone: 2 },
    });
    const { container } = await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    expect(section).toHaveTextContent(
      'In the last 7 days: 1,204 accepted automatically, 31 left to a person, 2 undone.',
    );
    await userEvent.click(within(section).getByRole('checkbox', { name: 'Accept files of any size without asking' }));
    setFileRule.mockResolvedValue({
      outcome: 'Proposed',
      acceptance: anAcceptance({
        ...acceptance,
        files: theFileRule({
          revision: 3,
          proposal: {
            anySize: true,
            largestUnasked: 30,
            proposedBy: 'Ada Admin',
            proposedByMe: false,
            proposedAtUtc: '2026-12-29T15:00:00Z',
            lapsesUtc: '2027-01-05T15:00:00Z',
          },
        }),
      }),
    });
    await userEvent.click(within(section).getByRole('button', { name: 'Save the size' }));
    expect(setFileRule).toHaveBeenCalledExactlyOnceWith(connection.id, true, 30, 2);
    expect(await screen.findByText(/^The size is proposed\./)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    confirmFileRule.mockResolvedValue(
      anAcceptance({ ...acceptance, files: theFileRule({ anySize: true, revision: 4 }) }),
    );
    await userEvent.click(within(section).getByRole('button', { name: 'Confirm the size' }));
    expect(confirmFileRule).toHaveBeenCalledExactlyOnceWith(connection.id, 3);
    expect(await screen.findByText(/^The size is confirmed\./)).toBeInTheDocument();
    expect(within(section).getByRole('checkbox', { name: 'Accept files of any size without asking' })).toBeChecked();
  });

  it('shows what is set to one who may not change it, and nothing where nothing comes in', async () => {
    permissions = ['interface.read', 'interface.configure'];
    acceptance = anAcceptance({
      kinds: [
        draftRule({ position: 'On', revision: 1, carriedOverFrom: 'AgencySetting' }),
        correctionRule({ options: [timeOption(36)] }),
      ],
    });
    const view = await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    expect(within(section).queryByRole('button')).toBeNull();
    expect(within(section).queryByRole('textbox')).toBeNull();
    expect(within(section).getByText('On: clean ones are accepted automatically')).toBeInTheDocument();
    expect(section).toHaveTextContent('Largest change of a time: 36 hours');
    // Carried over from the agency's setting, which started drafts and never wrote a correction.
    expect(within(section).getByText('Carried over by the upgrade')).toBeInTheDocument();
    expect(section).toHaveTextContent('by a setting for the whole agency');
    expect(section).not.toHaveTextContent('A correction of a restricted report');
    view.unmount();

    permissions = everything;
    const retired = await open(aCadConnection({ status: 'Retired' }));
    expect(screen.queryByRole('region', { name: 'Incoming data' })).toBeNull();
    retired.unmount();
    acceptance = anAcceptance();
    await open(aConnection({ status: 'Live' }));
    await screen.findByRole('grid', { name: 'Changes to this connection, newest first' });
    expect(screen.queryByRole('region', { name: 'Incoming data' })).toBeNull();
  });

  it('says what turning it on means where a kind is accepted with no one checking', async () => {
    acceptance = anAcceptance({ kinds: [draftRule({ position: 'On', revision: 1 }), correctionRule()] });
    const view = await open(aCadConnection({ status: 'Paused', beforeLive: [] }));
    await incoming();
    await userEvent.click(screen.getByRole('button', { name: 'Turn on' }));
    let question = await screen.findByRole('alertdialog', { name: 'Turn on County dispatch?' });
    expect(question).toHaveTextContent('with no one checking first: draft reports from calls. Anything else waits');
    expect(question).not.toHaveTextContent('until a person accepts it');
    view.unmount();

    // Stopped, the rules accept nothing, and the question says so.
    acceptance = { ...acceptance, stopped: true };
    await open(aCadConnection({ status: 'Paused', beforeLive: [] }));
    await incoming();
    await userEvent.click(screen.getByRole('button', { name: 'Turn on' }));
    question = await screen.findByRole('alertdialog', { name: 'Turn on County dispatch?' });
    expect(question).toHaveTextContent('Nothing it brings changes a report until a person accepts it.');
  });

  it('never says that a person accepts everything while what is accepted automatically is not read', async () => {
    acceptanceProblem = new ApiProblem(500, { status: 500, code: 'unexpected', title: 'Something went wrong.' });
    await open(aCadConnection({ status: 'Paused', beforeLive: [] }));
    await screen.findByText(/Could not load what this connection accepts automatically/);
    await userEvent.click(screen.getByRole('button', { name: 'Turn on' }));
    const question = await screen.findByRole('alertdialog', { name: 'Turn on County dispatch?' });
    expect(question).toHaveTextContent('What it accepts automatically has not loaded. Check Incoming data');
    expect(question).not.toHaveTextContent('Nothing it brings changes a report');
  });

  it('shows a refused change of a kind in the server’s words and reads the kinds again', async () => {
    acceptance = anAcceptance({ kinds: [draftRule({ position: 'On', revision: 1 })] });
    await open(aCadConnection({ status: 'Live' }));
    const section = await incoming();
    setAcceptance.mockRejectedValue(
      new ApiProblem(409, {
        status: 409,
        code: 'concurrency',
        title: 'Conflict',
        detail: 'Someone else changed this kind. Read it again.',
      }),
    );
    acceptance = anAcceptance({ kinds: [draftRule({ revision: 2 })] });
    await userEvent.click(within(section).getByRole('button', { name: `Turn off ${drafts}` }));
    expect(await screen.findByText(/Someone else changed this kind\. Read it again\./)).toBeInTheDocument();
    expect(await within(section).findByText('Off: a person decides each one')).toBeInTheDocument();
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
