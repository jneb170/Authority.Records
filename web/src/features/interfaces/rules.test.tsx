// "What is sent" (roadmap 1G.0 PR 14) with the router and the API replaced: the rule as a sentence, what a save and a change send, what each
// person may do, that a choice not saved is never lost to someone else's change, and what the dry run tells and to whom it does not.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Connection } from './api';
import type { DryRun, Rules, WouldBeSent } from './rules';
import { setUpSteps } from './steps';
import {
  aConnection,
  aDraftRule,
  aRule,
  arrestForBooking,
  aSending,
  countyJail,
  jailId,
  loopback,
  theRules,
  traffic,
} from './testConnection';

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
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
const jailsListed = () => Promise.resolve([{ id: jailId, label: 'County Detention Center' }]);
let readJails: () => Promise<unknown> = jailsListed;
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => readJails() }),
}));

let connection: Connection;
vi.mock('./api', async (original) => {
  const real = await original<typeof import('./api')>();
  return {
    ...real,
    connectionQuery: (id: string) => ({
      queryKey: real.interfaceKeys.detail(id),
      queryFn: () => Promise.resolve(connection),
    }),
  };
});
let rules: Rules;
const saveDraft = vi.fn();
const changeRule = vi.fn();
const dryRun = vi.fn<(run: DryRun) => Promise<WouldBeSent>>();
vi.mock('./rules', async (original) => {
  const real = await original<typeof import('./rules')>();
  return {
    ...real,
    rulesQuery: (id: string) => ({ queryKey: real.rulesKey(id), queryFn: () => Promise.resolve(rules) }),
    saveDraft: (...args: unknown[]) => saveDraft(...args) as unknown,
    changeRule: (...args: unknown[]) => changeRule(...args) as unknown,
    dryRunQuery: (id: string, run: DryRun, attempt: number) => ({
      ...real.dryRunQuery(id, run, attempt),
      queryFn: () => dryRun(run),
    }),
  };
});

const { RulesScreen } = await import('./RulesScreen');
const { rulesKey, ruleLine } = await import('./rules');
const { ApiProblem } = await import('../../api/problems');

const jail = (change: Partial<Connection> = {}) =>
  aConnection({
    name: 'County jail',
    connectorKey: 'county-jail',
    connector: countyJail,
    status: 'Live',
    statusLabel: 'On',
    ...change,
  });
const id = jail().id;
let client: QueryClient;

async function open(held: Rules, change: Partial<Connection> = {}) {
  rules = held;
  connection = jail(change);
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <RulesScreen connectionId={id} />
    </QueryClientProvider>,
  );
  await screen.findByRole('heading', { level: 1, name: 'What is sent' });
  return view;
}
const now = () => screen.getByRole('region', { name: 'What is sent now' });
const button = (name: string | RegExp) => screen.getByRole('button', { name });

async function chooseJail(name: string) {
  await userEvent.click(await screen.findByRole('button', { name: /Only if the person is taken to/ }));
  await userEvent.click(await screen.findByRole('option', { name }));
}

beforeEach(() => {
  permissions = everything;
  readJails = jailsListed;
  vi.clearAllMocks();
});

describe('the rule', () => {
  it('reads as a sentence, with what is left out, and is accessible', async () => {
    const live = aRule({ facilityId: jailId, facilityName: 'County Detention Center', heldBackFields: ['height'] });
    const { container } = await open(theRules(live));
    expect(now()).toHaveTextContent('Whenan arrest is recorded with a charge');
    expect(now()).toHaveTextContent('the person is taken to County Detention Center');
    expect(now()).toHaveTextContent('the arrest and its charges to County jail');
    expect(now()).toHaveTextContent('Leave outHeight');
    expect(now()).toHaveTextContent('put live by Sam Super');
    expect(within(screen.getByRole('grid')).getByText(/without 1 field$/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('starts as the usual one, whole and for any jail, and saves what was chosen', async () => {
    const draft = aDraftRule({ number: 1, facilityId: jailId, facilityName: 'County Detention Center' });
    saveDraft.mockImplementation(() => Promise.resolve((rules = theRules(draft))));
    const { container } = await open(theRules());
    expect(now()).toHaveTextContent('Nothing is sent to County jail: no rule is live.');
    expect(screen.getByRole('radio', { name: /^An arrest is recorded/ })).toBeChecked();
    expect(screen.getByText('Never sent, whatever the rule says')).toBeInTheDocument();
    expect(screen.getByText('Restricted by your agency')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(screen.getByRole('radio', { name: /^The report of such an arrest is approved/ }));
    expect(screen.getByText('The jail waits for the approval.')).toBeInTheDocument();
    await chooseJail('County Detention Center');
    await userEvent.click(screen.getByText(/^All 4 fields go/));
    expect(screen.getByText(/nothing without them: Last name, Date of birth\./)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('checkbox', { name: 'Weight' }));
    expect(screen.getByText('1 of 4 fields left out')).toBeInTheDocument();
    expect(screen.getByText('Changes not saved')).toBeInTheDocument();
    await userEvent.click(button('Save the draft'));

    expect(await screen.findByText(/^Version 1 is saved as a draft/)).toBeInTheDocument();
    expect(saveDraft).toHaveBeenCalledExactlyOnceWith(
      id,
      arrestForBooking,
      { trigger: 'Approved', facilityId: jailId, heldBack: ['weight'] },
      undefined,
    );
    expect(screen.queryByText('Changes not saved')).toBeNull();
    expect(button('Put version 1 live')).toBeEnabled();
  });

  it('is changed as a draft made from the live one, and can be left as it is', async () => {
    await open(theRules(aRule({ facilityId: jailId, facilityName: 'County Detention Center' })));
    expect(screen.queryByRole('button', { name: 'Save the draft' })).toBeNull();
    await userEvent.click(button('Change the rule'));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Change the rule' })).toHaveFocus());
    // The same as the live one is no change to save.
    expect(button('Save the draft')).toBeDisabled();
    await chooseJail('A jail, whichever it is');
    expect(button('Save the draft')).toBeEnabled();
    await userEvent.click(button('Leave it as it is'));
    expect(screen.queryByRole('button', { name: 'Save the draft' })).toBeNull();
    await waitFor(() => expect(within(now()).getByRole('heading')).toHaveFocus());
    expect(saveDraft).not.toHaveBeenCalled();
  });

  it('asks before a draft goes live, and says what happens to what was saved before', async () => {
    const live = aRule();
    const draft = aDraftRule({ trigger: 'Approved' });
    changeRule.mockImplementation(() =>
      Promise.resolve((rules = theRules(aRule({ id: 'r2', number: 2 }), aRule({ status: 'Earlier' })))),
    );
    await open(theRules(draft, live));
    await userEvent.click(button('Put version 2 live'));
    const question = await screen.findByRole('alertdialog', { name: 'Put version 2 live?' });
    expect(question).toHaveTextContent('An arrest saved earlier is sent only if it changes.');
    expect(question).toHaveTextContent('Version 1, which is live now, ends.');
    await userEvent.click(within(question).getByRole('button', { name: 'Put it live' }));
    expect(await screen.findByText(/^Version 2 is live\. From now on/)).toBeInTheDocument();
    expect(changeRule).toHaveBeenCalledExactlyOnceWith(id, draft, 'put-live');
  });

  it('is turned off and a draft discarded after a question, each naming the version on screen', async () => {
    const live = aRule();
    changeRule.mockResolvedValue(
      theRules(aRule({ status: 'TurnedOff', endedBy: 'Me', endedUtc: '2026-12-03T00:00:00' })),
    );
    await open(theRules(live));
    await userEvent.click(button('Turn it off'));
    const question = await screen.findByRole('alertdialog', { name: 'Turn the rule off?' });
    expect(question).toHaveTextContent('a change or a void of it no longer reaches them');
    await userEvent.click(within(question).getByRole('button', { name: 'Turn it off' }));
    expect(await screen.findByText(/^Version 1 is off/)).toBeInTheDocument();
    expect(changeRule).toHaveBeenCalledExactlyOnceWith(id, live, 'turn-off');
    expect(now()).toHaveTextContent('no rule is live');
  });

  it('shows what each version says that the live one does not, and brings one back into the form, not saved', async () => {
    const live = aRule({ id: 'r3', number: 3, heldBackFields: ['height'] });
    const old = aRule({ id: 'r2', number: 2, status: 'Earlier', trigger: 'Approved', heldBackFields: ['weight'] });
    const same = aRule({ number: 1, status: 'Earlier', heldBackFields: ['height'] });
    await open(theRules(live, old, same));
    const row = (n: number) =>
      within(screen.getByRole('grid')).getByText(`Version ${n}`).closest('[role="row"]') as HTMLElement;
    expect(row(2)).toHaveTextContent('Also leaves out Weight. Also sends Height');
    expect(row(1)).toHaveTextContent('The same');
    expect(within(row(1)).queryByRole('button')).toBeNull();
    await userEvent.click(button('Bring back version 2'));
    expect(
      await screen.findByText(/This is what version 2 said. Save the draft, then put it live/),
    ).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Change the rule' })).toHaveFocus());
    expect(screen.getByRole('radio', { name: /^The report/ })).toBeChecked();
    expect(saveDraft).not.toHaveBeenCalled();

    const draft = aDraftRule({ id: 'r4', number: 4, trigger: 'Approved', heldBackFields: ['weight'] });
    saveDraft.mockResolvedValue(theRules(draft, live, old, same));
    await userEvent.click(button('Save the draft'));
    expect(saveDraft).toHaveBeenCalledExactlyOnceWith(
      id,
      arrestForBooking,
      { trigger: 'Approved', facilityId: null, heldBack: ['weight'] },
      undefined,
    );
    expect(await screen.findByRole('button', { name: 'Put version 4 live' })).toBeEnabled();
  });

  it('does not bring a version back over choices that are nobody’s yet, nor for who may not change the rule', async () => {
    const rules = theRules(aRule({ id: 'r3', number: 3 }), aRule({ status: 'Earlier', heldBackFields: ['weight'] }));
    const { unmount } = await open(rules);
    await userEvent.click(button('Change the rule'));
    await userEvent.click(screen.getByRole('radio', { name: /^The report/ }));
    expect(button('Bring back version 1')).toBeDisabled();
    expect(
      screen.getByText('Save your changes first, or put the form back as it was, to bring a version back.'),
    ).toBeInTheDocument();
    unmount();
    permissions = ['interface.read', 'interface.activate'];
    await open(rules);
    expect(screen.queryByRole('button', { name: /Bring back/ })).toBeNull();
  });

  it('says why a change was refused, in the server’s words', async () => {
    const detail = 'Your agency requires a second person to put a rule live.';
    changeRule.mockRejectedValue(new ApiProblem(409, { status: 409, code: 'interface.second-person', detail }));
    await open({ ...theRules(aDraftRule()), secondPersonRequired: true });
    expect(screen.getByText(/requires a second person to put it live: not Ada Admin/)).toBeInTheDocument();
    await userEvent.click(button('Put version 2 live'));
    await userEvent.click(await screen.findByRole('button', { name: 'Put it live' }));
    expect(await screen.findByText(detail)).toBeInTheDocument();
    expect(screen.getByText(/Could not put the rule live/)).toBeInTheDocument();
  });

  it('keeps a choice not saved when someone else changed the rule, and does not save it over theirs', async () => {
    await open(theRules(aDraftRule()));
    await userEvent.click(screen.getByRole('radio', { name: /^The report/ }));
    expect(button('Put version 2 live')).toBeDisabled();
    const theirs = aDraftRule({ revision: 6, heldBackFields: ['height'] });
    act(() => client.setQueryData(rulesKey(id), theRules(theirs)));
    expect(await screen.findByText(/changed by someone else while you worked on it/)).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: /^The report/ })).toBeChecked();
    expect(button('Save the draft')).toBeDisabled();
    await userEvent.click(button('Drop my changes and load it'));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Version 2, a draft' })).toHaveFocus());
    expect(screen.getByRole('radio', { name: /^An arrest is recorded/ })).toBeChecked();
    expect(screen.getByText('1 of 4 fields left out')).toBeInTheDocument();
  });

  it('does not save choices made from a live version that someone else has replaced', async () => {
    // The server would take it: no draft is open, and none is named.
    await open(theRules(aRule()));
    await userEvent.click(button('Change the rule'));
    await userEvent.click(screen.getByRole('radio', { name: /^The report/ }));
    expect(button('Save the draft')).toBeEnabled();
    act(() =>
      client.setQueryData(
        rulesKey(id),
        theRules(aRule({ id: 'r2', number: 2, heldBackFields: ['height'] }), aRule({ status: 'Earlier' })),
      ),
    );
    expect(await screen.findByText(/changed by someone else while you worked on it/)).toBeInTheDocument();
    expect(button('Save the draft')).toBeDisabled();
  });

  it('keeps what is being changed when the live version is turned off meanwhile', async () => {
    const off = aRule({ status: 'TurnedOff', endedBy: 'Me', endedUtc: '2026-12-03T00:00:00' });
    const turnOff = async () => {
      await userEvent.click(button('Turn it off'));
      await userEvent.click(
        within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Turn it off' }),
      );
      expect(await screen.findByText(/^Version 1 is off/)).toBeInTheDocument();
    };
    changeRule.mockImplementation(() => Promise.resolve((rules = theRules(off))));
    const view = await open(theRules(aRule()));
    await userEvent.click(button('Change the rule'));
    await userEvent.click(screen.getByRole('radio', { name: /^The report/ }));
    await turnOff();
    expect(screen.getByRole('radio', { name: /^The report/ })).toBeChecked();
    expect(screen.getByText('Changes not saved')).toBeInTheDocument();
    expect(button('Save the draft')).toBeEnabled();
    view.unmount();

    // With a draft that someone else saved meanwhile, they are kept and cannot be saved over it.
    const theirs = aDraftRule({ revision: 6, heldBackFields: ['height'] });
    changeRule.mockImplementation(() => Promise.resolve((rules = theRules(theirs, off))));
    await open(theRules(aDraftRule(), aRule()));
    await userEvent.click(screen.getByRole('radio', { name: /^The report/ }));
    await turnOff();
    expect(screen.getByRole('radio', { name: /^The report/ })).toBeChecked();
    expect(screen.getByText(/changed by someone else while you worked on it/)).toBeInTheDocument();
    expect(button('Save the draft')).toBeDisabled();
  });

  it('says nothing of the list of jails when it could not be read', async () => {
    readJails = () => Promise.reject(new Error('offline'));
    await open(theRules(aDraftRule({ facilityId: jailId, facilityName: 'County Detention Center' })));
    expect(await screen.findByText(/Could not load your agency’s jails/)).toBeInTheDocument();
    expect(button(/Only if the person is taken to/)).toHaveTextContent(/County Detention Center$/);
    expect(screen.queryByText(/has no jail on its list|no longer on the list|cannot be saved or put live/)).toBeNull();
  });

  it('names a jail that has left the list, and asks for another', async () => {
    await open(theRules(aDraftRule({ facilityId: 'gone', facilityName: 'Old Jail' })));
    expect(await screen.findByText(/a rule for this jail cannot be saved or put live/)).toBeInTheDocument();
    expect(button(/Only if the person is taken to/)).toHaveTextContent('Old Jail (no longer on the list)');
  });

  it('offers a reader nothing, and the second person only what is theirs', async () => {
    permissions = ['interface.read'];
    const reader = await open(theRules(aDraftRule(), aRule()));
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.getByRole('region', { name: 'Version 2, a draft' })).toBeInTheDocument();
    expect(screen.getByText('Someone who may turn connections on can put it live.')).toBeInTheDocument();
    reader.unmount();
    permissions = ['interface.read', 'interface.activate'];
    await open(theRules(aDraftRule(), aRule()));
    expect(screen.getAllByRole('button').map((b) => b.textContent)).toEqual(['Turn it off', 'Put version 2 live']);
    expect(screen.queryByRole('region', { name: 'Try it on past arrests' })).toBeNull();
  });

  it('says on a connection not yet on that nothing is sent, and on a connector without records that there is no rule', async () => {
    const before = await open(theRules(aRule()), { status: 'Test', statusLabel: 'Testing' });
    expect(now()).toHaveTextContent('Nothing is sent by it until the connection is turned on');
    before.unmount();
    const retired = await open(theRules(aRule()), { status: 'Retired', statusLabel: 'Retired' });
    expect(now()).toHaveTextContent('The connection is retired: nothing is sent by it any more.');
    expect(within(now()).queryByRole('button')).toBeNull();
    retired.unmount();
    await open({ ...theRules(), messageTypes: [] }, { connector: loopback });
    expect(screen.getByText('This connection sends no records by a rule')).toBeInTheDocument();
  });
});

describe('the dry run', () => {
  const answer = (change: Partial<WouldBeSent> = {}): WouldBeSent => ({
    messageType: 'arrest-for-booking',
    from: '2026-12-01',
    to: '2026-12-24',
    releaseTable: 'TX-1',
    sent: 41,
    withheld: 2,
    notMatched: 7,
    reasons: [{ reason: 'RestrictedByAgency', label: 'Restricted by your agency', records: 2 }],
    records: [
      { recordType: 'Arrest', recordId: 'a1', recordNumber: 'A-1', sent: true, reasons: [] },
      {
        recordType: 'Arrest',
        recordId: 'a2',
        recordNumber: 'A-2',
        sent: false,
        reasons: [{ reason: 'RestrictedByAgency', label: 'Restricted by your agency' }],
      },
    ],
    notListed: 1,
    courtOrdersLeftOut: true,
    ...change,
  });
  const tryIt = async (from: string, to: string) => {
    const form = screen.getByRole('form', { name: 'Days to try' });
    for (const [label, value] of [
      ['Arrests from', from],
      ['To', to],
    ] as const) {
      const box = within(form).getByLabelText(label);
      await userEvent.clear(box);
      await userEvent.type(box, value);
    }
    await userEvent.click(within(form).getByRole('button', { name: 'Try it' }));
  };

  it('tries the rule on the page, saved or not, and says what it leaves out', async () => {
    dryRun.mockResolvedValue(answer());
    const { container } = await open(theRules(aDraftRule()));
    await chooseJail('County Detention Center');
    await tryIt('2026-12-01', '2026-12-24');
    expect(await screen.findByText(/this rule would have sent 41 arrests and held back 2\.$/)).toBeInTheDocument();
    expect(dryRun).toHaveBeenCalledExactlyOnceWith({
      type: 'arrest-for-booking',
      trigger: 'Recorded',
      facilityId: jailId,
      from: '2026-12-01',
      to: '2026-12-24',
    });
    expect(screen.getByText('Restricted by your agency: 2')).toBeInTheDocument();
    expect(screen.getByText(/^7 arrests of these days are not for this rule/)).toBeInTheDocument();
    expect(screen.getByText(/^Some or all court orders are left out of this answer/)).toBeInTheDocument();
    expect(screen.getByText(/^1 more is counted and not listed/)).toBeInTheDocument();
    const table = screen.getByRole('grid', { name: /^Arrests the rule is for/ });
    expect(within(table).getByRole('row', { name: /A-2/ })).toHaveTextContent(/Held back.*Restricted by your agency/);
    expect((await axe(container)).violations).toEqual([]);

    // The answer is of the rule as it was: a change of the rule takes it away.
    await userEvent.click(screen.getByRole('radio', { name: /^The report/ }));
    expect(screen.getByText('The rule was changed since: try it again.')).toBeInTheDocument();
    expect(screen.queryByText(/would have sent 41/)).toBeNull();
    // For good: the same rule again asks nothing by itself, and leaves the focus where it is.
    const usual = screen.getByRole('radio', { name: /^An arrest is recorded/ });
    await userEvent.click(usual);
    expect(screen.getByText('The rule was changed since: try it again.')).toBeInTheDocument();
    expect(dryRun).toHaveBeenCalledOnce();
    expect(usual).toHaveFocus();
  });

  it('asks again each time, after a failure and for the same days', async () => {
    dryRun.mockRejectedValueOnce(new Error('offline'));
    dryRun.mockResolvedValueOnce(answer());
    dryRun.mockResolvedValueOnce(answer({ sent: 42 }));
    await open(theRules(aRule()));
    await tryIt('2026-12-01', '2026-12-24');
    expect(await screen.findByText(/Could not try the rule/)).toBeInTheDocument();
    await userEvent.click(button('Try it'));
    expect(await screen.findByText(/would have sent 41 arrests/)).toBeInTheDocument();
    expect(screen.queryByText(/Could not try the rule/)).toBeNull();
    await userEvent.click(button('Try it'));
    expect(await screen.findByText(/would have sent 42 arrests/)).toBeInTheDocument();
    expect(dryRun).toHaveBeenCalledTimes(3);
  });

  it('says nothing of court orders to who is told of them, and when no arrest is one for the rule', async () => {
    dryRun.mockResolvedValue(
      answer({
        sent: 0,
        withheld: 0,
        notMatched: 0,
        reasons: [],
        records: [],
        notListed: 0,
        courtOrdersLeftOut: false,
      }),
    );
    await open(theRules(aRule()));
    await tryIt('2026-12-01', '2026-12-24');
    expect(await screen.findByText(/no arrest is one this rule is for\.$/)).toBeInTheDocument();
    expect(screen.queryByText(/court orders/i)).toBeNull();
  });

  it('asks for at most 31 days, the last not before the first, before it asks the server', async () => {
    await open(theRules(aRule()));
    await tryIt('2026-11-01', '2026-12-24');
    expect(await screen.findByText('Choose at most 31 days.')).toBeInTheDocument();
    await tryIt('2026-12-24', '2026-12-01');
    expect(await screen.findByText(/the last on or after the first/)).toBeInTheDocument();
    expect(dryRun).not.toHaveBeenCalled();
  });
});

describe('the set-up step', () => {
  const step = (change: Partial<Connection>, held: Rules | undefined) =>
    setUpSteps(jail(change), undefined, traffic(), undefined, aSending(), held, (utc) => utc.slice(0, 10)).find(
      (s) => s.key === 'rules',
    );

  it('is only a connection’s that sends by a rule, unknown until it is read, and done once one is live', () => {
    expect(step({ connector: loopback }, undefined)).toBeUndefined();
    expect(step({}, undefined)).toMatchObject({ isDone: false, isUnknown: true });
    expect(step({}, theRules(aDraftRule({ number: 1 })))).toMatchObject({
      isDone: false,
      details: ['Arrest for booking: version 1 is a draft', 'Nothing is sent until a rule is live'],
    });
    expect(step({ status: 'Test' }, theRules(aRule()))).toMatchObject({
      isDone: true,
      details: [
        'Arrest for booking: version 1, live since Dec 2, 2026',
        'Nothing is sent by it until the connection is turned on',
      ],
    });
    expect(ruleLine(aRule({ heldBackFields: ['a', 'b'] }))).toMatch(/without 2 fields$/);
  });
});
