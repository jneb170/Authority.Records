// The evidence item's page with the session and the HTTP client replaced: what it shows (the intake copy, where it is, the
// chain with late entries and corrections marked), the acts it offers by permission and state, an act recorded and refused,
// a hand-off received in the receiver's own session, and an item the user may not see.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { vehicleWithheldHint } from '../../components/PseudonymNote';
import { anEvent, anItem, aRequestRow, aTagOnlyItem, locations, people, settings } from './testEvidence';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
}));
const session = { userId: 'tech', permissions: [] as string[] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => session,
  hasPermission: (u: typeof session, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));

/** What the API answers, by method and path; every call is kept. */
const answers = new Map<string, unknown>();
const sent: { method: string; path: string; init: { body?: unknown } }[] = [];
const reply = (method: string) => (path: string, init: { body?: unknown }) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  if (answer instanceof Error) return Promise.reject(answer);
  const data = typeof answer === 'function' ? (answer as (i: unknown) => unknown)(init) : answer;
  return Promise.resolve({ data, response: new Response(null, { status: 200 }) });
};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));
/** Each file asked for, by the name it would be saved under. */
const saved: string[] = [];
vi.mock('../../api/download', () => ({
  fetchFile: async (send: () => Promise<unknown>, fileName: string) => {
    await send();
    return { blob: new Blob(), fileName };
  },
  saveFile: (file: { fileName: string }) => saved.push(file.fileName),
}));

const { EvidenceScreen } = await import('./EvidenceScreen');
const { ApiProblem } = await import('../../api/problems');

const item = anItem();
const dropLockers = {
  locationId: 'loc-drop',
  locationPath: 'Main property room / Drop lockers',
  userId: null,
  userName: null,
  userNumber: null,
  partyCode: null,
  partyPersonName: null,
  partyPersonNumber: null,
};
const submitted = anEvent({ to: dropLockers });
const accepted = anEvent({
  id: 'ev-2',
  sequence: 2,
  kind: 'Accepted',
  recordedByUserId: 'tech',
  recordedByName: 'Terry Technician',
  recordedByNumber: null,
  occurredAtUtc: '2026-12-10T16:00:00Z',
  recordedAtUtc: '2026-12-11T09:00:00Z',
  isLateEntry: true,
  reason: 'Accepted on paper during the outage',
  sealIntact: true,
  newValues: {
    quantity: 1,
    packagingCode: 'PaperBag',
    sealNumber: 'S-100',
    currencyAmount: null,
    grossWeight: null,
    weightUnit: null,
  },
});

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <EvidenceScreen id={item.id} />
    </QueryClientProvider>,
  );
}

const choose = async (u: ReturnType<typeof userEvent.setup>, label: RegExp, option: string) => {
  await u.click(screen.getByRole('button', { name: label }));
  await u.click(await screen.findByRole('option', { name: option }));
};

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  saved.length = 0;
  session.userId = 'tech';
  session.permissions = ['evidence.read', 'evidence.intake', 'evidence.custody', 'picklist.read'];
  answers.set('GET /api/v1/evidence/{id}', item);
  answers.set('GET /api/v1/evidence/{id}/chain', {
    itemId: item.id,
    tagNumber: item.tagNumber,
    events: [submitted, accepted],
  });
  answers.set('GET /api/v1/evidence/{id}/holds', {
    holds: [],
    retention: { eligibleOn: '2027-06-08', rules: ['Intake:180'], law: [] },
  });
  answers.set('GET /api/v1/evidence-dispositions', { items: [], pageNumber: 1, pageSize: 200, totalCount: 0 });
  answers.set('GET /api/v1/evidence-locations', locations);
  answers.set('GET /api/v1/evidence/people', people);
  answers.set('GET /api/v1/picklists/{type}', (init: unknown) => {
    const type = (init as { params: { path: { type: string } } }).params.path.type;
    return type === 'EvidenceCategory'
      ? [{ id: 'c1', value: 'GeneralEvidence', label: 'General evidence' }]
      : type === 'PropertyDescription'
        ? [{ id: 'p1', value: '13', label: 'Firearms' }]
        : [];
  });
});

describe('EvidenceScreen', () => {
  it('shows what the item is, where it is, and its chain with the late entry marked', async () => {
    const { container } = show();
    expect(await screen.findByRole('heading', { level: 1, name: 'Tag E26-00042' })).toBeInTheDocument();
    expect(await screen.findByText('Glock 19, Firearms')).toBeInTheDocument();
    expect(screen.getAllByText('Main property room / General shelving').length).toBeGreaterThan(0);
    const chain = await screen.findByRole('list', { name: 'Chain of custody' });
    const events = within(chain).getAllByRole('listitem');
    expect(events).toHaveLength(2);
    expect(within(events[1] as HTMLElement).getByText('Late entry')).toBeInTheDocument();
    expect(within(events[1] as HTMLElement).getByText(/Accepted on paper during the outage/)).toBeInTheDocument();
    expect(within(events[1] as HTMLElement).getByText('Seal intact')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says that the numbers of a protected victim’s vehicle are withheld', async () => {
    answers.set('GET /api/v1/evidence/{id}', {
      ...item,
      propertyItemId: null,
      intakeCopy: {
        ...item.intakeCopy,
        victimVehicleWithheld: true,
        serialNumberState: 'Unknown',
        serialNumberAsMarked: null,
      },
    });
    show();
    expect(await screen.findByText(`Withheld. ${vehicleWithheldHint}`)).toBeInTheDocument();
  });

  it('marks an event a correction re-routed as corrected, still counting, and the correction names it', async () => {
    answers.set('GET /api/v1/evidence/{id}/chain', {
      itemId: item.id,
      tagNumber: item.tagNumber,
      events: [
        submitted,
        { ...accepted, correctedByEventId: 'ev-3', isLateEntry: false },
        anEvent({
          id: 'ev-3',
          sequence: 3,
          kind: 'Corrected',
          correctsEventId: 'ev-2',
          reason: 'Wrong shelf',
          from: submitted.to,
          to: { ...dropLockers, locationId: 'loc-main', locationPath: 'Main property room' },
        }),
      ],
    });
    show();
    const chain = await screen.findByRole('list', { name: 'Chain of custody' });
    expect(within(chain).getByText('Corrected')).toBeInTheDocument();
    expect(within(chain).queryByText('Set aside by a correction')).not.toBeInTheDocument();
    expect(within(chain).getByText(/Corrected by event 3: it still counts/)).toBeInTheDocument();
    expect(within(chain).getByText('Corrects event 2.')).toBeInTheDocument();
  });

  it('names the receiver a correction sent a waiting hand-off to, not the first one', async () => {
    const person = (userId: string, userName: string) => ({
      ...dropLockers,
      locationId: null,
      locationPath: null,
      userId,
      userName,
    });
    answers.set(
      'GET /api/v1/evidence/{id}',
      anItem({
        status: 'InTransit',
        locationId: null,
        holderUserId: 'tech',
        pendingReceiverUserId: 'inv-2',
        pendingHandOffEventId: 'ev-h',
      }),
    );
    answers.set('GET /api/v1/evidence/{id}/chain', {
      itemId: item.id,
      tagNumber: item.tagNumber,
      events: [
        submitted,
        accepted,
        anEvent({
          id: 'ev-h',
          sequence: 3,
          kind: 'HandedOver',
          correctedByEventId: 'ev-c',
          to: person('inv-1', 'Ann First'),
        }),
        anEvent({
          id: 'ev-c',
          sequence: 4,
          kind: 'Corrected',
          correctsEventId: 'ev-h',
          from: person('tech', 'Terry Technician'),
          to: person('inv-2', 'Bo Second'),
        }),
      ],
    });
    show();
    expect(await screen.findByText('Bo Second, to record receiving it')).toBeInTheDocument();
    expect(screen.queryByText('Ann First, to record receiving it')).not.toBeInTheDocument();
  });

  it('marks an event a correction with no from and no to set aside', async () => {
    const moved = anEvent({ id: 'ev-4', sequence: 3, kind: 'Moved', correctedByEventId: 'ev-5' });
    answers.set('GET /api/v1/evidence/{id}/chain', {
      itemId: item.id,
      tagNumber: item.tagNumber,
      events: [
        submitted,
        accepted,
        moved,
        anEvent({ id: 'ev-5', sequence: 4, kind: 'Corrected', correctsEventId: 'ev-4', from: null, to: null }),
      ],
    });
    show();
    const chain = await screen.findByRole('list', { name: 'Chain of custody' });
    expect(within(chain).getByText('Set aside by a correction')).toBeInTheDocument();
    expect(within(chain).getByText('Corrects event 3.')).toBeInTheDocument();
  });

  it('offers no act to an officer who neither holds it nor is named', async () => {
    session.userId = 'officer-2';
    session.permissions = ['evidence.read', 'evidence.intake'];
    show();
    await screen.findByRole('heading', { level: 1, name: 'Tag E26-00042' });
    expect(screen.queryByRole('heading', { name: 'Record an act' })).not.toBeInTheDocument();
  });

  it('moves the item to the location chosen, and says so', async () => {
    const u = userEvent.setup();
    answers.set('POST /api/v1/evidence/custody-events', {
      items: [{ itemId: item.id, tagNumber: item.tagNumber, eventId: 'ev-9', kind: 'Moved', sequence: 3, version: 4 }],
    });
    show();
    await screen.findByRole('heading', { name: 'Record an act' });
    await choose(u, /\bAct\b/, 'Move');
    await choose(u, /Storage location/, 'Main property room (MAIN)');
    await u.click(screen.getByRole('button', { name: 'Move' }));
    await waitFor(() => expect(sent.some((s) => s.method === 'POST')).toBe(true));
    const post = sent.find((s) => s.method === 'POST');
    expect(post?.init.body).toMatchObject({
      kind: 'Moved',
      itemIds: [item.id],
      locationId: 'loc-main',
      occurredAt: null,
    });
    expect(await screen.findByText('Tag E26-00042 moved.')).toBeInTheDocument();
  });

  it('accepts a submission with the values as submitted, or sends what the custodian found different', async () => {
    const u = userEvent.setup();
    const waiting = anItem({
      status: 'Submitted',
      locationId: 'loc-drop',
      locationPath: 'Main property room / Drop lockers',
      submittedByUserId: 'officer',
    });
    answers.set('GET /api/v1/evidence/{id}', waiting);
    answers.set('POST /api/v1/evidence/custody-events', {
      items: [
        { itemId: item.id, tagNumber: item.tagNumber, eventId: 'ev-9', kind: 'Accepted', sequence: 2, version: 2 },
      ],
    });
    show();
    await screen.findByRole('heading', { name: 'Record an act' });
    const pieces = screen.getByRole('textbox', { name: /Pieces/ });
    expect(pieces).toHaveValue('1');
    await choose(u, /Storage location/, 'Main property room / General shelving (MAIN-GEN)');
    await choose(u, /\bSeal\b/, 'Intact');
    await u.click(screen.getByRole('button', { name: 'Accept into storage' }));
    await waitFor(() => expect(sent.some((s) => s.method === 'POST')).toBe(true));
    const asSubmitted = sent.find((s) => s.method === 'POST')?.init.body as Record<string, unknown>;
    expect(asSubmitted).toMatchObject({ kind: 'Accepted', locationId: 'loc-gen', sealIntact: true });
    expect(asSubmitted.values).toBeUndefined();

    // Found two pieces in the bag: the corrected values go with the acceptance.
    sent.length = 0;
    await u.clear(screen.getByRole('textbox', { name: /Pieces/ }));
    await u.type(screen.getByRole('textbox', { name: /Pieces/ }), '2');
    await choose(u, /Storage location/, 'Main property room / General shelving (MAIN-GEN)');
    await choose(u, /\bSeal\b/, 'Intact');
    await u.click(screen.getByRole('button', { name: 'Accept into storage' }));
    await waitFor(() => expect(sent.some((s) => s.method === 'POST')).toBe(true));
    expect(sent.find((s) => s.method === 'POST')?.init.body).toMatchObject({
      kind: 'Accepted',
      values: { quantity: 2, packagingCode: 'PaperBag', sealNumber: 'S-100' },
    });
  });

  it('starts another act afresh: a rejection’s reason is not carried into an acceptance', async () => {
    const u = userEvent.setup();
    answers.set(
      'GET /api/v1/evidence/{id}',
      anItem({ status: 'Submitted', locationId: 'loc-drop', locationPath: 'Main property room / Drop lockers' }),
    );
    show();
    await screen.findByRole('heading', { name: 'Record an act' });
    await choose(u, /\bAct\b/, 'Reject (send back)');
    await u.type(screen.getByRole('textbox', { name: /Reason/ }), 'No case number on the bag');
    await choose(u, /\bAct\b/, 'Accept into storage');
    expect(screen.getByRole('textbox', { name: /Reason/ })).toHaveValue('');
  });

  it('says what the screen checks first: a checkout needs who, a purpose and a due date', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('heading', { name: 'Record an act' });
    await choose(u, /\bAct\b/, 'Check out');
    await u.click(screen.getByRole('button', { name: 'Check out' }));
    const summary = await screen.findByRole('alert');
    expect(within(summary).getByText(/Choose who it goes to/)).toBeInTheDocument();
    expect(within(summary).getByText(/Choose the purpose of the checkout/)).toBeInTheDocument();
    expect(within(summary).getByText(/Give the date it is due back/)).toBeInTheDocument();
    expect(sent.some((s) => s.method === 'POST')).toBe(false);
  });

  it('shows a refusal of the one item in the server’s words, and records nothing', async () => {
    const u = userEvent.setup();
    answers.set(
      'POST /api/v1/evidence/custody-events',
      new ApiProblem(422, {
        code: 'evidence.batch.refused',
        status: 422,
        detail: 'Nothing was recorded: E26-00042 was refused. It is already in that location.',
        refusals: [{ item: 'E26-00042', code: 'evidence.move.same', message: 'It is already in that location.' }],
      } as never),
    );
    show();
    await screen.findByRole('heading', { name: 'Record an act' });
    await choose(u, /\bAct\b/, 'Move');
    await choose(u, /Storage location/, 'Main property room / General shelving (MAIN-GEN)');
    await u.click(screen.getByRole('button', { name: 'Move' }));
    expect(await screen.findByText(/It is already in that location/)).toBeInTheDocument();
    expect(screen.queryByText('Tag E26-00042 moved.')).not.toBeInTheDocument();
  });

  it('puts a refusal of the witness on the Witness field, not on the custodian’s', async () => {
    const u = userEvent.setup();
    answers.set(
      'GET /api/v1/evidence/{id}',
      anItem({ status: 'Submitted', locationId: null, holderUserId: 'tech', submittedByUserId: 'tech' }),
    );
    const message =
      'Ivy Investigator cannot confirm as a witness: they may not do that with this item in the evidence module.';
    answers.set(
      'POST /api/v1/evidence/custody-events',
      new ApiProblem(422, {
        code: 'evidence.batch.refused',
        status: 422,
        detail: `Nothing was recorded: E26-00042 was refused. ${message}`,
        refusals: [{ item: 'E26-00042', code: 'evidence.person.cannot-act', message }],
      } as never),
    );
    show();
    await screen.findByRole('heading', { name: 'Record an act' });
    await choose(u, /Where it goes/, 'Into a drop locker');
    await u.click(screen.getByRole('button', { name: /Drop locker/ }));
    await u.click((await screen.findAllByRole('option'))[0] as HTMLElement);
    await choose(u, /Witness/, 'Ivy Investigator');
    await u.click(screen.getByRole('button', { name: 'Submit it again' }));
    const summary = await screen.findByRole('alert');
    expect(within(summary).getByRole('link', { name: `Witness: ${message}` })).toHaveAttribute(
      'href',
      expect.stringMatching(/witness$/) as string,
    );
  });

  it('lets the person a hand-off is on its way to record receiving it, in their own session', async () => {
    const u = userEvent.setup();
    session.userId = 'inv';
    session.permissions = ['evidence.read', 'evidence.intake'];
    const handOff = anEvent({
      id: 'ev-out',
      sequence: 3,
      kind: 'CheckedOut',
      recordedByUserId: 'tech',
      recordedByName: 'Terry Technician',
      recordedByNumber: null,
    });
    answers.set(
      'GET /api/v1/evidence/{id}',
      anItem({
        status: 'InTransit',
        locationId: null,
        locationPath: null,
        holderUserId: 'tech',
        holderUserName: 'Terry Technician',
        pendingReceiverUserId: 'inv',
        pendingHandOffEventId: 'ev-out',
        dueOn: '2026-12-30',
      }),
    );
    answers.set('GET /api/v1/evidence/{id}/chain', {
      itemId: item.id,
      tagNumber: item.tagNumber,
      events: [submitted, accepted, handOff],
    });
    answers.set('POST /api/v1/evidence/confirmations', {
      itemId: item.id,
      eventId: 'ev-r',
      kind: 'Received',
      sequence: 4,
      version: 5,
      tagNumber: item.tagNumber,
    });
    show();
    expect(await screen.findByRole('heading', { name: 'Waiting for you' })).toBeInTheDocument();
    expect(await screen.findByText(/Terry Technician checked it out to you/)).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'I have received it' }));
    await waitFor(() =>
      expect(sent.find((s) => s.method === 'POST')?.init.body).toEqual({
        itemId: item.id,
        eventId: 'ev-out',
        occurredAt: null,
        reason: null,
      }),
    );
    expect(await screen.findByText('Tag E26-00042 received: you have it.')).toBeInTheDocument();
  });

  const posts = (path: string) => sent.filter((s) => s.method === 'POST' && s.path === path).map((s) => s.init.body);
  const recorded = (kind: string) => ({
    items: [{ itemId: item.id, tagNumber: item.tagNumber, eventId: 'ev-9', kind, sequence: 3, version: 4 }],
  });

  it('records a recount with the witness it asks for, and the counts alone', async () => {
    const u = userEvent.setup();
    answers.set('POST /api/v1/evidence/custody-events', recorded('Recounted'));
    show();
    await screen.findByRole('button', { name: /\bAct\b/ });
    await choose(u, /\bAct\b/, 'Recount it');
    expect(screen.queryByRole('textbox', { name: /Seal number/ })).not.toBeInTheDocument();
    const quantity = screen.getByRole('textbox', { name: /Pieces/ });
    await u.clear(quantity);
    await u.type(quantity, '2');
    await choose(u, /Witness/, 'Ivy Investigator');
    await u.type(screen.getByRole('textbox', { name: /Reason/ }), 'Two in the bag');
    await u.click(screen.getByRole('button', { name: 'Recount it' }));
    await waitFor(() => expect(posts('/api/v1/evidence/custody-events')).toHaveLength(1));
    expect(posts('/api/v1/evidence/custody-events')[0]).toMatchObject({
      kind: 'Recounted',
      witnessUserId: 'inv',
      reason: 'Two in the bag',
      // The packaging and the seal go along as they stand: a recount changes neither.
      values: { quantity: 2, packagingCode: 'PaperBag', sealNumber: 'S-100' },
    });
  });

  it('corrects where an acceptance put the item, from the event itself', async () => {
    const u = userEvent.setup();
    const path = '/api/v1/evidence/{id}/custody-events/{eventId}/correction';
    answers.set('GET /api/v1/evidence/{id}/chain', {
      itemId: item.id,
      tagNumber: item.tagNumber,
      events: [
        submitted,
        { ...accepted, to: { ...dropLockers, locationId: 'loc-main', locationPath: 'Main property room' } },
      ],
    });
    answers.set(`POST ${path}`, undefined);
    const { container } = show();
    await u.click(await screen.findByRole('button', { name: 'Correct event 2, accepted into storage' }));
    const form = screen.getByRole('form', { name: /^Correct event 2/ });
    expect(within(form).getByRole('heading', { level: 3 })).toHaveFocus();
    await u.click(within(form).getByRole('button', { name: 'Record the correction' }));
    expect(within(form).getAllByText('Choose the location.').length).toBeGreaterThan(0);
    expect(within(form).getAllByText('Say why it is corrected.').length).toBeGreaterThan(0);
    expect(posts(path)).toEqual([]);
    expect((await axe(container)).violations).toEqual([]);
    await u.click(within(form).getByRole('button', { name: /Storage location/ }));
    await u.click(await screen.findByRole('option', { name: 'Main property room / General shelving (MAIN-GEN)' }));
    await u.type(within(form).getByRole('textbox', { name: /Reason/ }), 'Wrong shelf');
    await u.click(within(form).getByRole('button', { name: 'Record the correction' }));
    await waitFor(() =>
      expect(posts(path)).toEqual([{ from: null, to: { locationId: 'loc-gen' }, reason: 'Wrong shelf' }]),
    );
    await waitFor(() => expect(screen.queryByRole('form', { name: /^Correct event 2/ })).not.toBeInTheDocument());
  });

  it('asks for a reclassification, the class left to the new category', async () => {
    const u = userEvent.setup();
    const path = '/api/v1/evidence/{id}/reclassification';
    answers.set(`POST ${path}`, undefined);
    answers.set('GET /api/v1/picklists/{type}', [
      { id: 'c1', value: 'GeneralEvidence', label: 'General evidence' },
      { id: 'c2', value: 'Documents', label: 'Documents' },
    ]);
    show();
    await u.click(await screen.findByRole('button', { name: 'Ask to change its category or class' }));
    const form = screen.getByRole('form', { name: 'Ask to reclassify' });
    await u.type(within(form).getByRole('textbox', { name: /Reason/ }), 'Papers only');
    await u.click(within(form).getByRole('button', { name: 'Ask to reclassify it' }));
    expect(within(form).getAllByText(/Nothing is changed yet/).length).toBeGreaterThan(0);
    await choose(u, /Category/, 'Documents');
    expect(within(form).getByRole('button', { name: /Retention class/ })).toHaveTextContent('The category’s own');
    await u.click(within(form).getByRole('button', { name: 'Ask to reclassify it' }));
    await waitFor(() =>
      expect(posts(path)).toEqual([
        {
          custodyReason: 'Evidence',
          categoryCode: 'Documents',
          retentionClass: null,
          seizureBasis: null,
          isFromPawnshop: null,
          values: null,
          reason: 'Papers only',
        },
      ]),
    );
  });

  it('puts a reclassification someone else asked for before an approver, who declines it only with a reason', async () => {
    const u = userEvent.setup();
    const path = '/api/v1/evidence/{id}/reclassification/confirm';
    const classes = {
      custodyReason: 'Evidence',
      categoryCode: 'GeneralEvidence',
      retentionClass: 'General',
      seizureBasis: null,
      isFromPawnshop: null,
    } as const;
    session.permissions = ['evidence.read', 'evidence.approve-disposition', 'picklist.read'];
    session.userId = 'chief';
    answers.set(`POST ${path}`, undefined);
    answers.set('GET /api/v1/evidence/{id}', anItem({ pendingReclassificationEventId: 'ev-3' }));
    answers.set('GET /api/v1/evidence/{id}/chain', {
      itemId: item.id,
      tagNumber: item.tagNumber,
      events: [
        submitted,
        accepted,
        anEvent({
          id: 'ev-3',
          sequence: 3,
          kind: 'ReclassifyRequested',
          recordedByUserId: 'tech',
          recordedByName: 'Terry Technician',
          recordedByNumber: null,
          reason: 'Held for the owner',
          oldClassification: classes,
          newClassification: { ...classes, custodyReason: 'Safekeeping' },
        }),
      ],
    });
    show();
    const form = await screen.findByRole('form', { name: 'Answer the reclassification' });
    expect(within(form).getByText('Held as: Evidence, to become Safekeeping')).toBeInTheDocument();
    expect(within(form).queryByText(/^Category:/)).not.toBeInTheDocument();
    await u.click(within(form).getByRole('button', { name: 'Decline it' }));
    expect(within(form).getAllByText('Say why the reclassification is declined.').length).toBeGreaterThan(0);
    expect(posts(path)).toEqual([]);
    await u.click(within(form).getByRole('button', { name: 'Confirm the change' }));
    await waitFor(() => expect(posts(path)).toEqual([{ requestEventId: 'ev-3', confirm: true, reason: null }]));
  });

  it('prints its label and its chain for court, naming who the copy is for, only with records.print', async () => {
    const u = userEvent.setup();
    const { unmount } = show();
    await screen.findByRole('heading', { level: 1, name: 'Tag E26-00042' });
    expect(screen.queryByRole('button', { name: /^Print/ })).not.toBeInTheDocument();
    unmount();
    session.permissions = [...session.permissions, 'records.print'];
    show();
    await u.click(await screen.findByRole('button', { name: 'Print its label' }));
    await waitFor(() => expect(saved).toEqual(['evidence-labels.pdf']));
    await u.type(screen.getByRole('textbox', { name: /Copy for/ }), 'County court ');
    await u.click(screen.getByRole('button', { name: 'Print the chain of custody' }));
    await waitFor(() => expect(saved).toHaveLength(2));
    expect(posts('/api/v1/evidence/labels')).toEqual([{ tags: ['E26-00042'] }]);
    expect(posts('/api/v1/evidence/{id}/print')).toEqual([{ recipient: 'County court' }]);
  });

  it('says an item the user may not see is not found', async () => {
    answers.set(
      'GET /api/v1/evidence/{id}',
      new ApiProblem(404, { code: 'not-found', status: 404, detail: 'Not found' }),
    );
    show();
    expect(await screen.findByRole('heading', { level: 1, name: 'Evidence item not found' })).toBeInTheDocument();
  });

  it('prints only a pointer to the evidence prints', async () => {
    show();
    await screen.findByRole('heading', { level: 1, name: 'Tag E26-00042' });
    const pointer = screen.getByTestId('print-pointer');
    expect(pointer).toHaveAttribute('aria-hidden', 'true');
    expect(pointer).toHaveTextContent('This page is not a printable copy of the record.');
    expect(document.body).toHaveAttribute('data-print-pointer', '1');
  });

  it('says how long it is kept and by which rule, and lists its requests with a way to ask for one', async () => {
    answers.set('GET /api/v1/evidence-dispositions', {
      items: [aRequestRow()],
      pageNumber: 1,
      pageSize: 200,
      totalCount: 1,
    });
    show();
    expect(await screen.findByText('Jun 8, 2027, if nothing holds it then')).toBeInTheDocument();
    expect(screen.getByText('180 days from its intake')).toBeInTheDocument();
    expect(screen.getByText('Nothing holds it.')).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'Request 90001: destroy' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Ask to dispose of it or keep it' })).toBeInTheDocument();
    expect(
      sent.find((s) => s.path === '/api/v1/evidence-dispositions')?.init as { params?: { query?: object } },
    ).toMatchObject({ params: { query: { ItemId: item.id } } });
  });

  it('offers a reader without custody no request to make, and shows no card when there is none', async () => {
    session.permissions = ['evidence.read'];
    show();
    await screen.findByText('180 days from its intake');
    await waitFor(() => expect(screen.queryByText('Loading the requests…')).not.toBeInTheDocument());
    expect(screen.queryByRole('heading', { name: 'Disposition requests' })).not.toBeInTheDocument();
  });

  it('tells the witness of a destruction what confirming does, and shows a return on the chain as the server tells it', async () => {
    session.userId = 'inv';
    session.permissions = ['evidence.read', 'evidence.intake'];
    answers.set('GET /api/v1/evidence/{id}', {
      ...item,
      disposedKind: 'Destroyed',
      pendingWitnessEventId: 'ev-3',
      pendingWitnessUserId: 'inv',
    });
    const destroyed = anEvent({
      id: 'ev-3',
      sequence: 3,
      kind: 'Destroyed',
      recordedByName: 'Terry Technician',
      recordedByNumber: null,
      witnessUserId: 'inv',
      witnessName: 'Ivy Investigator',
      dispositionRequestId: 'd1',
      destructionMethodCode: 'Incineration',
      attestations: ['NoObjectionReceived'],
      wordsWithheld: true,
    });
    const returned = anEvent({
      id: 'ev-4',
      sequence: 4,
      kind: 'ReleasedToOwner',
      recipientNotShown: true,
      wordsWithheld: true,
      identificationSeen: 'DriverLicense',
    });
    answers.set('GET /api/v1/evidence/{id}/chain', {
      itemId: item.id,
      tagNumber: item.tagNumber,
      events: [submitted, accepted, destroyed, returned],
    });
    show();
    expect(await screen.findByRole('button', { name: 'I saw it destroyed' })).toBeInTheDocument();
    expect(screen.getByText(/Confirm it only if you saw it destroyed/)).toBeInTheDocument();
    expect(await screen.findByText('How: Incineration')).toBeInTheDocument();
    expect(screen.getByText(/^Confirmed: No written objection/)).toBeInTheDocument();
    // The destruction's own line: the return below says what is withheld of it in its own words.
    expect(screen.getAllByText('What was written about it is withheld.')).toHaveLength(1);
    expect(screen.getByText(/someone you may not see in the name index/)).toHaveTextContent('Who took it is withheld.');
    expect(screen.getByText('Identification shown: driver license')).toBeInTheDocument();
  });
});

describe('EvidenceScreen, for an item told by its tag alone', () => {
  beforeEach(() => {
    session.permissions = [
      'evidence.read',
      'evidence.intake',
      'evidence.custody',
      'evidence.hold',
      'evidence.approve-disposition',
      'picklist.read',
      'records.print',
    ];
    answers.set('GET /api/v1/evidence/{id}', aTagOnlyItem());
  });

  it('shows its tag, its shelf and that it is under a legal hold, and asks for nothing else of it', async () => {
    const { container } = show();
    expect(await screen.findByRole('heading', { level: 1, name: 'Tag E26-00077' })).toBeInTheDocument();
    expect(screen.getByText('Legal hold')).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Where it is' })).toHaveTextContent(
      'Main property room / General shelving',
    );
    expect(screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent)).toEqual([
      'Where it is',
      'Record an act',
      'Print',
    ]);
    // Neither its chain, its holds nor its disposals: the server would refuse the first, and the page has no place for the rest.
    expect(new Set(sent.map((s) => s.path))).toEqual(new Set(['/api/v1/evidence/{id}', '/api/v1/evidence-locations']));
    expect(screen.queryByRole('button', { name: /chain of custody/ })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('moves it as of now, without asking when', async () => {
    const u = userEvent.setup();
    answers.set('POST /api/v1/evidence/custody-events', {
      items: [
        { itemId: item.id, tagNumber: 'E26-00077', eventId: 'ev-9', kind: 'Moved', sequence: null, version: null },
      ],
    });
    show();
    await screen.findByRole('heading', { level: 1, name: 'Tag E26-00077' });
    expect(screen.queryByText('When it happened')).not.toBeInTheDocument();
    await choose(u, /Storage location/, 'Main property room (MAIN)');
    await u.click(screen.getByRole('button', { name: 'Move' }));
    expect(await screen.findByText(/^Tag E26-00077 moved/)).toBeInTheDocument();
    const act = sent.find((s) => s.path === '/api/v1/evidence/custody-events');
    expect(act?.init.body).toMatchObject({ kind: 'Moved', itemIds: [aTagOnlyItem().id], occurredAt: null });
  });

  it('offers to check it in while it is on no shelf, and says no more of where it is', async () => {
    answers.set('GET /api/v1/evidence/{id}', aTagOnlyItem({ locationId: null, locationPath: null }));
    show();
    expect(await screen.findByText('Not on a shelf')).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Check in' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Move' })).not.toBeInTheDocument();
  });
});
