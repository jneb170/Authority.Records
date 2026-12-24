// A disposition request's page and its steps, with the session, the router and the HTTP client replaced: which steps are offered from
// what the server says of the reader, the request each sends, a refusal shown in the server's words, and what a reader may not know.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Disposition } from './dispositionApi';
import { aRequest, aRequestItem, aTagOnlyRequestItem, people, settings, someTerms } from './testEvidence';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle' }),
}));
const session = { userId: 'tech', permissions: [] as string[] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => session,
  hasPermission: (u: typeof session, p: string) => u.permissions.includes(p),
}));
const agency = { ...settings };
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: agency, error: null }) }));

const answers = new Map<string, unknown>();
const sent: { method: string; path: string; init: { body?: unknown } }[] = [];
const reply = (method: string) => (path: string, init: { body?: unknown }) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  if (answer instanceof Error) return Promise.reject(answer);
  return Promise.resolve({ data: answer, response: new Response(null, { status: 200 }) });
};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));
const saved: string[] = [];
vi.mock('../../api/download', () => ({
  fetchFile: async (send: () => Promise<unknown>, fileName: string) => {
    await send();
    return { blob: new Blob(), fileName };
  },
  saveFile: (file: { fileName: string }) => saved.push(file.fileName),
}));

const { ApiProblem } = await import('../../api/problems');
const { DispositionScreen } = await import('./DispositionScreen');

const path = '/api/v1/evidence-dispositions/{id}';
const bodies = (step: string) =>
  sent.filter((s) => s.path === `${path}${step}` && s.method !== 'GET').map((s) => s.init.body);

function show(request: Disposition) {
  answers.set(`GET ${path}`, request);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return {
    client,
    ...render(
      <QueryClientProvider client={client}>
        <DispositionScreen id={request.id} />
      </QueryClientProvider>,
    ),
  };
}

const steps = async () => {
  await screen.findByRole('heading', { level: 1, name: 'Disposition request 90001' });
  const card = screen.queryByRole('region', { name: 'What you can do' });
  return card
    ? within(card)
        .getAllByRole('button')
        .map((b) => b.textContent)
    : [];
};
const choose = async (u: ReturnType<typeof userEvent.setup>, label: RegExp, option: string) => {
  await u.click(screen.getByRole('button', { name: label }));
  await u.click(await screen.findByRole('option', { name: option }));
};

const custodian = ['evidence.read', 'evidence.intake', 'evidence.custody', 'picklist.read'];
const approver = ['evidence.read', 'evidence.approve-disposition'];

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  saved.length = 0;
  session.userId = 'tech';
  session.permissions = custodian;
  agency.evidenceTakesStateTerms = false;
  answers.set('GET /api/v1/evidence/people', people);
  answers.set('GET /api/v1/picklists/{type}', [{ id: 'm', value: 'Incineration', label: 'Incineration, witnessed' }]);
});

describe('DispositionScreen', () => {
  it('says what is asked for and what each item still needs, and leaves the prosecutor’s sign-off of the requester’s own request to another', async () => {
    const { container } = show(
      aRequest({ items: [aRequestItem({ blockers: ['evidence.on-hold'], mayGoOn: '2027-01-15' })] }),
    );
    // Whoever asked may change or cancel it, and nothing else.
    expect(await steps()).toEqual(['Change the request', 'Cancel the request']);
    expect(await screen.findByText('Incineration, witnessed')).toBeInTheDocument();
    expect(screen.getByText('Needs the sign-off of its case officer and the prosecutor.')).toBeInTheDocument();
    expect(screen.getByText('It is on hold.')).toBeInTheDocument();
    expect(screen.getByText('The law lets it go on Jan 15, 2027 at the earliest.')).toBeInTheDocument();
    expect(screen.getByText(/another custodian records the prosecutor’s sign-off/)).toBeInTheDocument();
    // Without records.print there is no paper to offer.
    expect(screen.queryByRole('button', { name: 'Print the disposition record' })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('offers a reader nothing to do', async () => {
    session.userId = 'reader';
    session.permissions = ['evidence.read'];
    show(aRequest());
    expect(await steps()).toEqual([]);
  });

  it('lets the case officer sign off the version read, and no other step', async () => {
    const u = userEvent.setup();
    session.userId = 'officer';
    session.permissions = ['evidence.read'];
    answers.set(`POST ${path}/sign-offs`, { status: 'Requested' });
    const { container } = show(
      aRequest({ termsVersion: 3, items: [aRequestItem({ isCaseOfficer: true, callerMaySignAsCaseOfficer: true })] }),
    );
    expect(await steps()).toEqual(['Sign off as case officer']);
    await u.click(screen.getByRole('button', { name: 'Sign off as case officer' }));
    expect(screen.getByRole('heading', { name: 'Sign off as case officer' })).toHaveFocus();
    expect((await axe(container)).violations).toEqual([]);
    await u.click(screen.getByRole('button', { name: 'Sign off' }));
    expect(await screen.findByText('You signed off 1 item.')).toBeInTheDocument();
    expect(bodies('/sign-offs')).toEqual([
      expect.objectContaining({ kind: 'CaseOfficer', termsVersion: 3, itemIds: ['item-1'], prosecutorName: null }),
    ]);
  });

  it('records the prosecutor’s sign-off with what the document must say, only once all of it is given', async () => {
    const u = userEvent.setup();
    session.userId = 'cora';
    answers.set(`POST ${path}/sign-offs`, { status: 'Requested' });
    show(
      aRequest({
        items: [
          aRequestItem({ callerMayRecordProsecutor: true, prosecutorMustAttest: 'the drugs are no longer needed' }),
        ],
      }),
    );
    expect(await steps()).toContain('Record the prosecutor’s sign-off');
    await u.click(screen.getByRole('button', { name: 'Record the prosecutor’s sign-off' }));
    await u.click(screen.getByRole('button', { name: 'Record the sign-off' }));
    expect(screen.getAllByText('Name the prosecutor who signed.').length).toBeGreaterThan(0);
    expect(bodies('/sign-offs')).toEqual([]);
    await u.type(screen.getByRole('textbox', { name: /^Prosecutor/ }), 'Ada Counsel');
    await u.type(screen.getByRole('textbox', { name: /^Office/ }), 'County Attorney');
    await u.type(screen.getByLabelText(/^Day signed/), '2026-12-21');
    await u.type(screen.getByRole('textbox', { name: /^Document/ }), 'Letter 12');
    await u.click(screen.getByRole('checkbox', { name: 'The document says what the law asks of it' }));
    expect(screen.getByText('It must say that: the drugs are no longer needed.')).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Record the sign-off' }));
    await waitFor(() =>
      expect(bodies('/sign-offs')).toEqual([
        {
          kind: 'Prosecutor',
          termsVersion: 1,
          itemIds: ['item-1'],
          prosecutorName: 'Ada Counsel',
          prosecutorOffice: 'County Attorney',
          signedOn: '2026-12-21',
          documentReference: 'Letter 12',
          attestsGround: true,
        },
      ]),
    );
  });

  it('offers a decision only on the items the server lets the user decide, and shows its refusal by tag', async () => {
    const u = userEvent.setup();
    session.userId = 'chief';
    session.permissions = approver;
    answers.set(
      `POST ${path}/decisions`,
      new ApiProblem(422, {
        code: 'evidence.batch.refused',
        detail: 'Nothing was recorded.',
        refusals: [{ item: 'E26-00042', code: 'evidence.on-hold', message: 'A hold was placed on it today.' }],
      } as never),
    );
    show(
      aRequest({
        items: [
          aRequestItem({ signOffsNeeded: [], callerMayDecide: true }),
          aRequestItem({ itemId: 'item-2', tagNumber: 'E26-00043', signOffsNeeded: [] }),
        ],
      }),
    );
    expect(await steps()).toEqual(['Approve', 'Deny', 'Cancel the request']);
    await u.click(screen.getByRole('button', { name: 'Approve' }));
    await u.click(screen.getByRole('button', { name: 'Approve it' }));
    expect(await screen.findByText(/A hold was placed on it today/)).toHaveTextContent('E26-00042');
    expect(bodies('/decisions')).toEqual([{ termsVersion: 1, approve: true, itemIds: ['item-1'], note: null }]);
    // The form is kept, to correct or close.
    await u.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Approve' })).toHaveFocus());
  });

  it('asks why an item is denied, and starts with none of several chosen', async () => {
    const u = userEvent.setup();
    session.userId = 'chief';
    session.permissions = approver;
    answers.set(`POST ${path}/decisions`, { status: 'Requested' });
    show(
      aRequest({
        items: [
          aRequestItem({ callerMayDecide: true }),
          aRequestItem({ itemId: 'item-2', tagNumber: 'E26-00043', callerMayDecide: true }),
        ],
      }),
    );
    await steps();
    await u.click(screen.getByRole('button', { name: 'Deny' }));
    await u.click(screen.getByRole('button', { name: 'Deny it' }));
    expect(screen.getAllByText('Choose at least one item.').length).toBeGreaterThan(0);
    expect(screen.getAllByText('Say why it is denied, in at least 5 characters.').length).toBeGreaterThan(0);
    expect(bodies('/decisions')).toEqual([]);
    await u.click(screen.getByRole('checkbox', { name: 'E26-00043' }));
    await u.type(screen.getByRole('textbox', { name: /^Note/ }), 'Needed for the appeal');
    await u.click(screen.getByRole('button', { name: 'Deny it' }));
    await waitFor(() =>
      expect(bodies('/decisions')).toEqual([
        { termsVersion: 1, approve: false, itemIds: ['item-2'], note: 'Needed for the appeal' },
      ]),
    );
  });

  it('tells an approver who asked for it, or had a part in it, why no decision is offered', async () => {
    session.permissions = [...custodian, ...approver];
    const { unmount } = show(aRequest());
    await steps();
    expect(screen.getByText('You asked for this, so someone else approves or denies it.')).toBeInTheDocument();
    unmount();
    session.userId = 'cora';
    show(aRequest());
    await steps();
    expect(screen.getByText(/You had a part in these items/)).toBeInTheDocument();
  });

  it('records a destruction with its witness and what is confirmed', async () => {
    const u = userEvent.setup();
    answers.set(`POST ${path}/carry-out`, { status: 'Approved' });
    const ready = { signOffsNeeded: [], callerMayCarryOut: true, attestationsNeeded: ['NoObjectionReceived' as const] };
    const { container } = show(aRequest({ status: 'Approved', items: [aRequestItem(ready)] }));
    await steps();
    await u.click(screen.getByRole('button', { name: 'Record the destruction' }));
    expect((await axe(container)).violations).toEqual([]);
    await u.click(screen.getByRole('button', { name: 'Record the destruction' }));
    expect(screen.getAllByText('Name the second person who watched it.').length).toBeGreaterThan(0);
    expect(screen.getAllByText('Confirm each of these, or do not carry it out yet.').length).toBeGreaterThan(0);
    await choose(u, /Witness/, 'Ivy Investigator');
    await u.click(screen.getByRole('checkbox', { name: /No written objection/ }));
    await u.click(screen.getByRole('button', { name: 'Record the destruction' }));
    expect(await screen.findByText(/It counts once the witness confirms it/)).toBeInTheDocument();
    expect(bodies('/carry-out')).toEqual([
      {
        termsVersion: 1,
        itemIds: ['item-1'],
        witnessUserId: 'inv',
        receipt: null,
        identification: null,
        attestations: ['NoObjectionReceived'],
        occurredAt: null,
        reason: null,
      },
    ]);
  });

  it('gives an item back on identification, naming who took it only when told, and warns that the name was merged', async () => {
    const u = userEvent.setup();
    session.permissions = [...custodian, 'records.read'];
    answers.set('GET /api/v1/names/{id}', {
      id: 'n1',
      recordNumber: 12,
      lastOrBusinessName: 'Doe-Smith',
      firstName: 'Jane',
    });
    answers.set(`POST ${path}/carry-out`, { status: 'Completed' });
    show(
      aRequest({
        kind: 'ReturnToOwner',
        status: 'Approved',
        terms: someTerms({
          destructionMethodCode: null,
          recipientNameId: 'n1',
          recipientName: 'Doe, Jane',
          recipientMergedSince: true,
        }),
        items: [aRequestItem({ signOffsNeeded: [], callerMayCarryOut: true, attestationsNeeded: ['StolenCheckMade'] })],
      }),
    );
    await steps();
    expect((await screen.findAllByText(/merged into another since: Doe-Smith, Jane \(#12\)/)).length).toBeGreaterThan(
      0,
    );
    await u.click(screen.getByRole('button', { name: 'Give it back' }));
    expect(screen.queryByRole('textbox', { name: /badge number/ })).not.toBeInTheDocument();
    await choose(u, /Identification shown/, 'Passport');
    await u.click(screen.getByRole('checkbox', { name: /stolen check was made/ }));
    await u.click(screen.getByRole('button', { name: 'Give it back' }));
    await waitFor(() =>
      expect(bodies('/carry-out')).toEqual([
        expect.objectContaining({
          identification: 'Passport',
          receipt: null,
          witnessUserId: null,
          attestations: ['StolenCheckMade'],
        }),
      ]),
    );
  });

  it('changes what is asked for, keeping what the terms say and sending no field of another kind', async () => {
    const u = userEvent.setup();
    answers.set(`PUT ${path}`, { status: 'Requested', termsVersion: 2 });
    show(aRequest());
    await steps();
    await u.click(screen.getByRole('button', { name: 'Change the request' }));
    const reason = screen.getByRole('textbox', { name: /^Reason/ });
    expect(reason).toHaveValue('No longer needed');
    // What only a state's law asks for is not shown where it asks for nothing.
    expect(screen.queryByText('What your state’s law asks for')).not.toBeInTheDocument();
    await u.clear(reason);
    await u.type(reason, 'The case is over');
    // A tag typed and not entered would be left out unsaid.
    await u.type(screen.getByRole('textbox', { name: /Add items/ }), 'e26-00050');
    await u.click(screen.getByRole('button', { name: 'Save the change' }));
    expect(screen.getAllByText(/is not in the list yet/).length).toBeGreaterThan(0);
    await u.type(screen.getByRole('textbox', { name: /Add items/ }), '{Enter}');
    await u.click(screen.getByRole('button', { name: 'Save the change' }));
    await waitFor(() => expect(bodies('')).toHaveLength(1));
    expect(bodies('')[0]).toMatchObject({
      termsVersion: 1,
      addTags: ['E26-00050'],
      terms: { reason: 'The case is over', destructionMethodCode: 'Incineration', partyCode: null, state: null },
    });
  });

  it('says that nothing changed where the server took the same terms again', async () => {
    const u = userEvent.setup();
    answers.set(`PUT ${path}`, { status: 'Requested', termsVersion: 1 });
    show(aRequest());
    await steps();
    await u.click(screen.getByRole('button', { name: 'Change the request' }));
    await u.type(screen.getByRole('textbox', { name: /^Reason/ }), ' ');
    await u.click(screen.getByRole('button', { name: 'Save the change' }));
    expect(await screen.findByText(/^Nothing was changed/)).toBeInTheDocument();
    expect(screen.queryByText(/signed off and approved again/)).not.toBeInTheDocument();
  });

  it('offers the prosecutor’s sign-off only of the items the server lets the user record', async () => {
    const u = userEvent.setup();
    session.userId = 'cora';
    show(
      aRequest({
        items: [
          aRequestItem({ callerMayRecordProsecutor: true }),
          // The user put this one on the request.
          aRequestItem({ itemId: 'item-2', tagNumber: 'E26-00043' }),
        ],
      }),
    );
    await steps();
    expect(
      screen.getByText(/put an item on it, approved it, or recorded or watched a destruction/),
    ).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Record the prosecutor’s sign-off' }));
    const form = screen.getByRole('form', { name: 'Record the prosecutor’s sign-off' });
    expect(form).toHaveTextContent('For tag E26-00042.');
    expect(form).not.toHaveTextContent('E26-00043');
  });

  it('asks again for what is confirmed when an item is added to those chosen', async () => {
    const u = userEvent.setup();
    const ready = { signOffsNeeded: [], callerMayCarryOut: true, attestationsNeeded: ['NoObjectionReceived' as const] };
    show(
      aRequest({
        status: 'Approved',
        items: [aRequestItem(ready), aRequestItem({ ...ready, itemId: 'item-2', tagNumber: 'E26-00043' })],
      }),
    );
    await steps();
    await u.click(screen.getByRole('button', { name: 'Record the destruction' }));
    await u.click(screen.getByRole('checkbox', { name: 'E26-00043' }));
    const confirm = screen.getByRole('checkbox', { name: /No written objection/ });
    await u.click(confirm);
    expect(confirm).toBeChecked();
    await u.click(screen.getByRole('checkbox', { name: 'E26-00043' }));
    expect(confirm).not.toBeChecked();
    await u.click(screen.getByRole('checkbox', { name: 'E26-00043' }));
    expect(confirm).toBeChecked();
  });

  it('offers a sign-off asked for since of a destruction that waits for its witness, and no approval of what lacks one', async () => {
    session.userId = 'cora';
    session.permissions = [...custodian, ...approver];
    const outcome = {
      custodyEventId: 'e',
      awaitsWitness: true,
      carriedOutAtUtc: '2026-12-22T15:00:00Z',
      carriedOutByName: 'Terry Technician',
      carriedOutByUserId: 'tech',
      termsVersion: 1,
      witnessConfirmedAtUtc: null,
      witnessName: 'Ivy Investigator',
      witnessUserId: 'inv',
    };
    const { unmount } = show(
      aRequest({ status: 'Approved', items: [aRequestItem({ outcome, callerMayRecordProsecutor: true })] }),
    );
    expect(await steps()).toEqual(['Record the prosecutor’s sign-off']);
    unmount();
    // Denied it may be, whatever stands in its way.
    session.permissions = approver;
    show(aRequest({ items: [aRequestItem({ signOffsNeeded: ['Prosecutor'], callerMayDecide: true })] }));
    expect(await steps()).toEqual(['Deny', 'Cancel the request']);
  });

  it('says that the people to choose a witness from could not be read', async () => {
    const u = userEvent.setup();
    answers.set('GET /api/v1/evidence/people', new Error('offline'));
    show(aRequest({ status: 'Approved', items: [aRequestItem({ signOffsNeeded: [], callerMayCarryOut: true })] }));
    await steps();
    await u.click(screen.getByRole('button', { name: 'Record the destruction' }));
    expect(await screen.findByText(/Could not load the people to choose from/)).toBeInTheDocument();
  });

  it('closes an open step when the request changes under it, and says to look whether it was recorded', async () => {
    const u = userEvent.setup();
    session.userId = 'chief';
    session.permissions = approver;
    const item = aRequestItem({ signOffsNeeded: [], callerMayDecide: true });
    answers.set(
      `POST ${path}/decisions`,
      new ApiProblem(409, { code: 'evidence.disposition.terms-changed', detail: 'What is asked for changed.' }),
    );
    show(aRequest({ items: [item] }));
    await steps();
    await u.click(screen.getByRole('button', { name: 'Approve' }));
    answers.set(`GET ${path}`, aRequest({ termsVersion: 2, items: [item] }));
    await u.click(screen.getByRole('button', { name: 'Approve it' }));
    expect(await screen.findByText(/The request changed while “Approve” was open/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeInTheDocument();
  });

  it('tells who watched that it waits for them, or that it can no longer be confirmed, never both', async () => {
    session.userId = 'inv';
    const outcome = {
      custodyEventId: 'e',
      awaitsWitness: true,
      carriedOutAtUtc: '2026-12-22T15:00:00Z',
      carriedOutByName: 'Terry Technician',
      carriedOutByUserId: 'tech',
      termsVersion: 1,
      witnessConfirmedAtUtc: null,
      witnessName: 'Ivy Investigator',
      witnessUserId: 'inv',
    };
    const waiting = { outcome, signOffsNeeded: [] };
    const { unmount } = show(aRequest({ status: 'Approved', items: [aRequestItem(waiting)] }));
    // Nothing on it is changed or cancelled while the destruction waits.
    expect(await steps()).toEqual([]);
    expect(
      screen.getByText(/You are named as the witness of a destruction here. Confirm what you saw/),
    ).toBeInTheDocument();
    expect(screen.queryByText('A destruction can no longer be confirmed')).not.toBeInTheDocument();
    unmount();
    // Nor is it confirmed before a sign-off that the rules came to ask for.
    const lacking = show(
      aRequest({ status: 'Approved', items: [aRequestItem({ ...waiting, signOffsNeeded: ['Prosecutor'] })] }),
    );
    expect(await steps()).toEqual([]);
    expect(screen.getByText(/An item that still needs a sign-off cannot be confirmed/)).toBeInTheDocument();
    expect(screen.queryByText(/Confirm what you saw/)).not.toBeInTheDocument();
    lacking.unmount();
    // Of two, the one that can be is, and the other is said to wait.
    const both = show(
      aRequest({
        status: 'Approved',
        items: [
          aRequestItem(waiting),
          aRequestItem({ ...waiting, itemId: 'item-2', tagNumber: 'E26-00043', signOffsNeeded: ['Prosecutor'] }),
        ],
      }),
    );
    expect(await steps()).toEqual([]);
    const told = screen.getByText(/Confirm what you saw/);
    expect(told).toHaveTextContent(/An item that still needs a sign-off cannot be confirmed/);
    both.unmount();
    show(
      aRequest({
        status: 'Approved',
        items: [aRequestItem({ ...waiting, blockers: ['evidence.disposition.not-approved'] })],
      }),
    );
    expect(await steps()).toEqual([]);
    expect(screen.queryByText(/You are named as the witness of a destruction here/)).not.toBeInTheDocument();
    expect(screen.getByText('A destruction can no longer be confirmed')).toBeInTheDocument();
    expect(screen.getByText(/it counts once Ivy Investigator confirms it as witness/)).toBeInTheDocument();
  });

  it('takes an item off beside one whose destruction waits for its witness', async () => {
    session.userId = 'cora';
    const outcome = {
      custodyEventId: 'e',
      awaitsWitness: true,
      carriedOutAtUtc: '2026-12-22T15:00:00Z',
      carriedOutByName: 'Terry Technician',
      carriedOutByUserId: 'tech',
      termsVersion: 1,
      witnessConfirmedAtUtc: null,
      witnessName: 'Ivy Investigator',
      witnessUserId: 'inv',
    };
    show(
      aRequest({
        status: 'Approved',
        items: [
          aRequestItem({ outcome, signOffsNeeded: [] }),
          aRequestItem({ itemId: 'item-2', tagNumber: 'E26-00043', signOffsNeeded: [] }),
        ],
      }),
    );
    expect(await steps()).toEqual(['Take items off']);
  });

  it('records what the party already has apart from what is handed over now', async () => {
    const u = userEvent.setup();
    session.userId = 'cora';
    show(
      aRequest({
        kind: 'TransferPermanently',
        status: 'Approved',
        terms: someTerms({ partyCode: 'Court', destructionMethodCode: null }),
        items: [
          aRequestItem({ signOffsNeeded: [], callerMayCarryOut: true }),
          aRequestItem({
            itemId: 'item-2',
            tagNumber: 'E26-00043',
            status: 'CheckedOut',
            signOffsNeeded: [],
            callerMayCarryOut: true,
          }),
        ],
      }),
    );
    await steps();
    await u.click(screen.getByRole('button', { name: 'Record the transfer' }));
    expect(screen.getByRole('checkbox', { name: 'E26-00042' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'E26-00043' })).not.toBeChecked();
    await u.click(screen.getByRole('checkbox', { name: 'E26-00043' }));
    await u.type(screen.getByRole('textbox', { name: /Who took it for them/ }), 'Casey Clerk');
    await u.click(screen.getByRole('button', { name: 'Record the transfer' }));
    expect(screen.getAllByText(/The party already has E26-00043/).length).toBeGreaterThan(0);
    expect(bodies('/carry-out')).toEqual([]);
    await u.click(screen.getByRole('checkbox', { name: 'E26-00043' }));
    await u.click(screen.getByRole('button', { name: 'Record the transfer' }));
    await waitFor(() => expect(bodies('/carry-out')).toHaveLength(1));
    expect(bodies('/carry-out')[0]).toMatchObject({ itemIds: ['item-1'], receipt: { personName: 'Casey Clerk' } });
  });

  it('leaves the last item of a step to be chosen where the user had not chosen it', async () => {
    const u = userEvent.setup();
    session.userId = 'chief';
    session.permissions = approver;
    const first = aRequestItem({ callerMayDecide: true });
    const second = aRequestItem({ itemId: 'item-2', tagNumber: 'E26-00043', callerMayDecide: true });
    const { client } = show(aRequest({ items: [first, second] }));
    await steps();
    await u.click(screen.getByRole('button', { name: 'Deny' }));
    // Someone else denied the first one meanwhile.
    answers.set(`GET ${path}`, aRequest({ items: [{ ...first, state: 'Denied', callerMayDecide: false }, second] }));
    await client.invalidateQueries();
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: 'E26-00042' })).toBeNull());
    expect(screen.getByRole('checkbox', { name: 'E26-00043' })).not.toBeChecked();
  });

  it('says what is out of the reader’s sight, and offers no change of it', async () => {
    session.userId = 'cora';
    show(
      aRequest({
        kind: 'ReturnToOwner',
        partNotShown: true,
        wordsWithheld: true,
        terms: someTerms({ reason: null, destructionMethodCode: null, recipientNotShown: true }),
        items: [aRequestItem({ signOffsNeeded: ['CaseOfficer'] })],
      }),
    );
    expect(await steps()).toEqual(['Take items off', 'Cancel the request']);
    expect(screen.getByText(/Part of this request is out of your sight/)).toBeInTheDocument();
    expect(screen.getByText('Someone who is not shown to you.')).toBeInTheDocument();
    expect(
      screen.getByText(/^Withheld: it may say what you may not read. So is anything else typed on the request/),
    ).toBeInTheDocument();
  });

  it('says that a request with an item under a legal hold waits for a custodian of records, and offers only to take the others off', async () => {
    session.userId = 'cora';
    session.permissions = [...custodian, 'evidence.approve-disposition'];
    const { container } = show(
      aRequest({
        kind: 'TransferPermanently',
        partNotShown: true,
        wordsWithheld: true,
        terms: someTerms({ reason: null, destructionMethodCode: null }),
        items: [aRequestItem({ signOffsNeeded: [] }), aTagOnlyRequestItem()],
      }),
    );
    expect(await steps()).toEqual(['Take items off']);
    expect(screen.getByText('This request waits for a custodian of records')).toBeInTheDocument();
    expect(screen.queryByText(/Part of this request is out of your sight/)).not.toBeInTheDocument();
    expect(
      screen.getByText('An item here is under a legal hold, so a custodian of records decides the request.'),
    ).toBeInTheDocument();
    const row = screen.getByText('E26-00077').closest('li') as HTMLElement;
    expect(row).toHaveTextContent('E26-00077Legal holdMain property room / General shelving');
    expect(screen.getByText('Outside party').nextElementSibling).toHaveTextContent('Not shown to you.');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says of a return whose recipient the reader is not told that it is not shown, never leaving it out', async () => {
    session.permissions = ['evidence.read'];
    show(
      aRequest({
        kind: 'ReturnToOwner',
        wordsWithheld: true,
        terms: someTerms({ reason: null, destructionMethodCode: null }),
      }),
    );
    expect(await steps()).toEqual([]);
    expect(screen.getByText('Goes back to').nextElementSibling).toHaveTextContent('Not shown to you.');
  });

  it('prints the record however the request stands, for who may print', async () => {
    const u = userEvent.setup();
    session.permissions = ['evidence.read', 'records.print'];
    show(aRequest({ status: 'Denied', items: [aRequestItem({ state: 'Denied' })] }));
    await steps();
    await u.type(screen.getByRole('textbox', { name: /Copy for/ }), 'County Attorney');
    await u.click(screen.getByRole('button', { name: 'Print the disposition record' }));
    await waitFor(() => expect(saved).toEqual(['disposition-record-90001.pdf']));
    expect(bodies('/print')).toEqual([{ recipient: 'County Attorney' }]);
  });

  it('is not found where the server does not give it', async () => {
    const missing = aRequest();
    show(missing);
    answers.set(`GET ${path}`, new ApiProblem(404, { code: 'not-found' }));
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <DispositionScreen id="not-an-id" />
      </QueryClientProvider>,
    );
    expect(await screen.findByRole('heading', { name: 'Disposition request not found' })).toBeInTheDocument();
  });
});
