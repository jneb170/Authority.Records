// The holds over an item and a report, with the session, the router and the HTTP client replaced: each told as the server tells it, and
// what whoever holds evidence.hold may do about it.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Hold } from './holdApi';
import { anItem, settings } from './testEvidence';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
}));
const session = { userId: 'tech', permissions: [] as string[] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => session,
  hasPermission: (u: typeof session, p: string) => u.permissions.includes(p),
}));
const answers = new Map<string, unknown>();
const sent: { method: string; path: string; init: { body?: unknown; params?: unknown } }[] = [];
const reply = (method: string) => (path: string, init: { body?: unknown }) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  if (answer instanceof Error) return Promise.reject(answer);
  // An answer still to come is a promise.
  return Promise.resolve(answer).then((data) => ({ data, response: new Response(null, { status: 200 }) }));
};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));
const bodies = (path: string) => sent.filter((s) => s.path === path && s.method === 'POST').map((s) => s.init.body);

const { ApiProblem } = await import('../../api/problems');
const { ItemHolds, ReportHolds } = await import('./HoldsPanel');

const show = (card: ReactNode) => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return { client, ...render(<QueryClientProvider client={client}>{card}</QueryClientProvider>) };
};
const choose = async (u: ReturnType<typeof userEvent.setup>, label: RegExp, option: string) => {
  await u.click(screen.getByRole('button', { name: label }));
  await u.click(await screen.findByRole('option', { name: option }));
};

const aHold = (over: Partial<Hold> = {}): Hold => ({
  holdId: 'h1',
  reason: 'LegalHold',
  court: null,
  orderNumber: null,
  courtOrderId: null,
  note: null,
  onUnseenReport: false,
  ownerType: null,
  ownerId: null,
  placedAtUtc: '2026-12-12T15:00:00Z',
  placedByName: 'Cora Custodian',
  placedByUserId: 'cora',
  lift: null,
  ...over,
});
const retention = {
  eligibleOn: null,
  rules: ['ReportClosed:30', 'OnSignOff'],
  law: ['The law keeps it for 40 years.'],
};

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  session.permissions = ['evidence.read', 'evidence.hold'];
});

describe('ItemHolds', () => {
  it('names each hold as the server does, with how long the item is kept, and offers a reader nothing to change', async () => {
    session.permissions = ['evidence.read'];
    answers.set('GET /api/v1/evidence/{id}/holds', {
      holds: [aHold(), aHold({ holdId: null, reason: 'ReportOpen', onUnseenReport: true, placedAtUtc: null })],
      retention,
    });
    const { container } = show(<ItemHolds item={anItem()} settings={settings} />);
    const list = await screen.findByRole('list', { name: 'Holds in force' });
    expect(within(list).getByText('Legal hold')).toBeInTheDocument();
    expect(within(list).getByText('From a related report.')).toBeInTheDocument();
    expect(screen.getByText('The law keeps it for 40 years.')).toBeInTheDocument();
    expect(screen.getByText('Until the case officer and the prosecutor sign it off')).toBeInTheDocument();
    expect(screen.getByText(/^No day can be given:/)).toBeInTheDocument();
    expect(screen.queryAllByRole('button')).toEqual([]);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('places a hold by a court’s order, with its court and number', async () => {
    const u = userEvent.setup();
    answers.set('GET /api/v1/evidence/{id}/holds', { holds: [], retention });
    answers.set('POST /api/v1/evidence/{id}/holds', { id: 'h2' });
    const { container } = show(<ItemHolds item={anItem()} settings={settings} />);
    await u.click(await screen.findByRole('button', { name: 'Place a hold on this item' }));
    await choose(u, /Why it is held/, 'Court order');
    await u.click(screen.getByRole('button', { name: 'Place the hold' }));
    expect(screen.getAllByText('Name the court that ordered the evidence kept.').length).toBeGreaterThan(0);
    expect((await axe(container)).violations).toEqual([]);
    await u.type(screen.getByRole('textbox', { name: /^Court/ }), '296th District Court');
    await u.type(screen.getByRole('textbox', { name: /^Order or cause number/ }), '296-1');
    await u.click(screen.getByRole('button', { name: 'Place the hold' }));
    expect(await screen.findByText('The hold is placed.')).toBeInTheDocument();
    expect(bodies('/api/v1/evidence/{id}/holds')).toEqual([
      { reason: 'CourtOrder', court: '296th District Court', orderNumber: '296-1', note: null },
    ]);
  });

  it('lifts a hold somebody placed, and shows the refusal in the server’s words', async () => {
    const u = userEvent.setup();
    answers.set('GET /api/v1/evidence/{id}/holds', { holds: [aHold()], retention });
    answers.set(
      'POST /api/v1/evidence-holds/{id}/lift',
      new ApiProblem(422, { code: 'evidence.hold.lifted', detail: 'Someone lifted this hold already.' }),
    );
    show(<ItemHolds item={anItem()} settings={settings} />);
    await u.click(await screen.findByRole('button', { name: 'Lift the hold: Legal hold' }));
    expect(screen.queryByText(/It holds a whole report/)).not.toBeInTheDocument();
    await u.type(screen.getByRole('textbox', { name: /^Reason/ }), 'The appeal is over');
    await u.click(screen.getByRole('button', { name: 'Lift the hold' }));
    expect(await screen.findByText(/Someone lifted this hold already/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Reason/ })).toHaveValue('The appeal is over');
  });

  it('says from an item’s page that lifting a report’s hold lets go of every item on the report', async () => {
    const u = userEvent.setup();
    answers.set('GET /api/v1/evidence/{id}/holds', {
      holds: [aHold({ ownerType: 'Incident', ownerId: 'i1' })],
      retention,
    });
    show(<ItemHolds item={anItem()} settings={settings} />);
    await u.click(await screen.findByRole('button', { name: 'Lift the hold: Legal hold' }));
    expect(screen.getByText(/It holds a whole report: every item of evidence on that report/)).toBeInTheDocument();
  });

  it('places nothing on an item whose custody has ended', async () => {
    answers.set('GET /api/v1/evidence/{id}/holds', { holds: [], retention: null });
    show(<ItemHolds item={anItem({ status: 'Disposed' })} settings={settings} />);
    expect(await screen.findByText('Its custody has ended: nothing holds it.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Place a hold/ })).not.toBeInTheDocument();
  });
});

describe('ReportHolds', () => {
  const report = <ReportHolds ownerType="Incident" ownerId="inc-1" settings={settings} />;

  it('records that the prosecution a report leads to is over', async () => {
    const u = userEvent.setup();
    answers.set('GET /api/v1/evidence-holds', {
      holds: [],
      voidedReportHeld: false,
      prosecutionPending: true,
      releases: [],
    });
    answers.set('POST /api/v1/evidence-hold-releases', { id: 'r1' });
    show(report);
    await u.click(await screen.findByRole('button', { name: 'Record that the prosecution is over' }));
    await u.click(screen.getByRole('button', { name: 'Record it' }));
    expect(screen.getAllByText('Give the day the prosecution concluded.').length).toBeGreaterThan(0);
    await u.type(screen.getByRole('textbox', { name: /Court or prosecutor/ }), 'County Court 3');
    await u.type(screen.getByRole('textbox', { name: /Cause number/ }), 'C-77');
    await u.type(screen.getByLabelText(/Day it concluded/), '2026-12-01');
    await u.click(screen.getByRole('button', { name: 'Record it' }));
    await waitFor(() =>
      expect(bodies('/api/v1/evidence-hold-releases')).toEqual([
        expect.objectContaining({
          kind: 'ProsecutionConcluded',
          ownerType: 'Incident',
          ownerId: 'inc-1',
          court: 'County Court 3',
          reference: 'C-77',
          prosecutionConcludedOn: '2026-12-01',
        }),
      ]),
    );
  });

  it('records the end of a prosecution again, to put a wrong day right', async () => {
    const u = userEvent.setup();
    const ended = (id: string, on: string) => ({
      id,
      kind: 'ProsecutionConcluded',
      court: 'County Court 3',
      reference: 'C-77',
      prosecutionConcludedOn: on,
      reason: null,
      recordedAtUtc: '2026-12-02T15:00:00Z',
      recordedByUserId: 'cora',
      recordedByName: 'Cora Custodian',
    });
    answers.set('GET /api/v1/evidence-holds', {
      holds: [],
      voidedReportHeld: false,
      prosecutionPending: false,
      releases: [ended('r2', '2026-12-01'), ended('r1', '2026-11-01')],
    });
    answers.set('POST /api/v1/evidence-hold-releases', { id: 'r3' });
    show(report);
    await u.click(await screen.findByRole('checkbox', { name: 'Show the ended ones' }));
    // On the one that stands only, the last recorded.
    await u.click(await screen.findByRole('button', { name: 'Record its end again' }));
    await u.type(screen.getByRole('textbox', { name: /Court or prosecutor/ }), 'County Court 3');
    await u.type(screen.getByRole('textbox', { name: /Cause number/ }), 'C-77');
    await u.type(screen.getByLabelText(/Day it concluded/), '2026-10-01');
    await u.click(screen.getByRole('button', { name: 'Record it' }));
    expect(await screen.findByText('The end of the prosecution is recorded.')).toBeInTheDocument();
    expect(bodies('/api/v1/evidence-hold-releases')).toEqual([
      expect.objectContaining({ ownerType: 'Incident', ownerId: 'inc-1', prosecutionConcludedOn: '2026-10-01' }),
    ]);
  });

  it('sends a hold once, though the button is pressed again while the holds are read again', async () => {
    const u = userEvent.setup();
    const none = { holds: [], voidedReportHeld: false, prosecutionPending: false, releases: [] };
    answers.set('GET /api/v1/evidence-holds', none);
    answers.set('POST /api/v1/evidence-holds', { id: 'h3' });
    show(report);
    await u.click(await screen.findByRole('button', { name: 'Hold this report’s evidence' }));
    await choose(u, /Why it is held/, 'Prosecutor’s request');
    let read: (answer: unknown) => void = () => undefined;
    answers.set('GET /api/v1/evidence-holds', new Promise((resolve) => (read = resolve)));
    const place = screen.getByRole('button', { name: 'Place the hold' });
    await u.click(place);
    await waitFor(() => expect(bodies('/api/v1/evidence-holds')).toHaveLength(1));
    await u.click(place);
    read(none);
    expect(await screen.findByText('The hold is placed.')).toBeInTheDocument();
    expect(bodies('/api/v1/evidence-holds')).toHaveLength(1);
  });

  it('keeps the holds and the box in place while the ended ones are read', async () => {
    const u = userEvent.setup();
    const none = { holds: [], voidedReportHeld: false, prosecutionPending: false, releases: [] };
    answers.set('GET /api/v1/evidence-holds', none);
    show(report);
    const box = await screen.findByRole('checkbox', { name: 'Show the ended ones' });
    let read: (answer: unknown) => void = () => undefined;
    answers.set('GET /api/v1/evidence-holds', new Promise((resolve) => (read = resolve)));
    await u.click(box);
    expect(box).toHaveFocus();
    expect(screen.getByText('Loading the ended ones…')).toBeInTheDocument();
    read(none);
    expect(await screen.findByText('None has ended.')).toBeInTheDocument();
    expect(box).toHaveFocus();
  });

  it('closes an open form when the page moves to another report', async () => {
    const u = userEvent.setup();
    answers.set('GET /api/v1/evidence-holds', {
      holds: [],
      voidedReportHeld: false,
      prosecutionPending: true,
      releases: [],
    });
    const { client, rerender } = show(report);
    await u.click(await screen.findByRole('button', { name: 'Record that the prosecution is over' }));
    expect(screen.getByRole('textbox', { name: /Cause number/ })).toBeInTheDocument();
    rerender(
      <QueryClientProvider client={client}>
        <ReportHolds ownerType="Incident" ownerId="inc-2" settings={settings} />
      </QueryClientProvider>,
    );
    expect(await screen.findByRole('button', { name: 'Record that the prosecution is over' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /Cause number/ })).toBeNull();
  });

  it('keeps what was typed when reading the holds again fails', async () => {
    const u = userEvent.setup();
    answers.set('GET /api/v1/evidence-holds', {
      holds: [],
      voidedReportHeld: false,
      prosecutionPending: false,
      releases: [],
    });
    const { client } = show(report);
    await u.click(await screen.findByRole('button', { name: 'Hold this report’s evidence' }));
    await u.type(screen.getByRole('textbox', { name: /Note/ }), 'Kept for the appeal');
    answers.set('GET /api/v1/evidence-holds', new Error('offline'));
    await client.invalidateQueries();
    expect(await screen.findByText(/Could not load the holds/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Note/ })).toHaveValue('Kept for the appeal');
  });

  it('holds everything on the report, and offers nothing without evidence.hold', async () => {
    const u = userEvent.setup();
    answers.set('GET /api/v1/evidence-holds', {
      holds: [],
      voidedReportHeld: false,
      prosecutionPending: false,
      releases: [],
    });
    answers.set('POST /api/v1/evidence-holds', { id: 'h3' });
    const { unmount } = show(report);
    await u.click(await screen.findByRole('button', { name: 'Hold this report’s evidence' }));
    await choose(u, /Why it is held/, 'Prosecutor’s request');
    await u.click(screen.getByRole('button', { name: 'Place the hold' }));
    await waitFor(() =>
      expect(bodies('/api/v1/evidence-holds')).toEqual([
        { ownerType: 'Incident', ownerId: 'inc-1', reason: 'Prosecutor', court: null, orderNumber: null, note: null },
      ]),
    );
    unmount();
    session.permissions = ['evidence.read'];
    show(report);
    expect(await screen.findByText(/No hold is placed on this report’s evidence/)).toBeInTheDocument();
    expect(screen.queryAllByRole('button')).toEqual([]);
  });
});
