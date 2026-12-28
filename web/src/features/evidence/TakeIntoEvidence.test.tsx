// "Take into evidence" on the incident's Property card (D1 to D5), with the session and the HTTP client replaced: offered on
// an entry that says the agency has the item, never a stolen one; the form sends what the officer chose; the server's
// refusal lands on its field; once taken in, the entry shows its tag instead of the button.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Incident } from '../incidents/api';
import type { ReportProperty } from '../property/api';
import { aListItem, locations, people, settings } from './testEvidence';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
}));
const session = { userId: 'officer', permissions: [] as string[], roles: [] as string[] };
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => session,
}));

const answers = new Map<string, unknown>();
const sent: { method: string; path: string; init: { body?: unknown } }[] = [];
const reply = (method: string) => (path: string, init: { body?: unknown; params?: { path?: { type?: string } } }) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  const data = typeof answer === 'function' ? (answer as (i: unknown) => unknown)(init) : answer;
  if (data instanceof Error) return Promise.reject(data);
  return Promise.resolve({ data, response: new Response(null, { status: method === 'POST' ? 201 : 200 }) });
};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));

const { IncidentPropertySection } = await import('../property/IncidentPropertySection');
const { ApiProblem } = await import('../../api/problems');

const incident = {
  id: 'inc-1',
  recordNumber: 41,
  status: 'Closed',
  reviewStatus: 'Approved',
  isDeleted: false,
  isVoided: false,
} as Incident;

const entry = (over: Partial<ReportProperty>) =>
  ({
    involvementId: 'inv-1',
    propertyItemId: 'item-1',
    itemRecordNumber: 7,
    itemNumber: 1,
    roleId: 'r',
    roleValue: '6',
    roleLabel: 'Seized',
    nibrsLossType: '6',
    sequenceNumber: 1,
    involvedOn: null,
    propertyDescriptionCode: '13',
    propertyDescriptionLabel: 'Firearms',
    make: 'Glock',
    model: '19',
    isIdentifiable: true,
    serialNumberState: 'Unknown',
    quantity: 1,
    value: 400,
    isValueUnknown: false,
    drugLines: [],
    copiedAtUtc: '2026-12-01T10:00:00Z',
    ...over,
  }) as unknown as ReportProperty;

const evidenceList = (items: unknown[]) => ({ items, pageNumber: 1, pageSize: 200, totalCount: items.length });

/** The Property card with each item's row opened: what may be done with an item stands in its row (roadmap 4.13). */
async function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <IncidentPropertySection incident={incident} settings={settings} headingId="sec-property" />
    </QueryClientProvider>,
  );
  for (const open of await screen.findAllByRole('button', { name: /^Open / })) await userEvent.click(open);
  return view;
}

const choose = async (u: ReturnType<typeof userEvent.setup>, label: RegExp, option: string) => {
  await u.click(screen.getByRole('button', { name: label }));
  await u.click(await screen.findByRole('option', { name: option }));
};

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  session.permissions = ['records.read', 'property.read', 'picklist.read', 'evidence.read', 'evidence.intake'];
  answers.set('GET /api/v1/incidents/{id}/property', [
    entry({}),
    entry({ involvementId: 'inv-2', itemNumber: 2, roleValue: '7', roleLabel: 'Stolen', propertyItemId: 'item-2' }),
  ]);
  answers.set('GET /api/v1/evidence', evidenceList([]));
  answers.set('GET /api/v1/evidence-locations', locations);
  answers.set('GET /api/v1/evidence/people', people);
  answers.set('GET /api/v1/picklists/{type}', (init: unknown) => {
    const type = (init as { params: { path: { type: string } } }).params.path.type;
    if (type === 'EvidenceCategory') return [{ id: 'c1', value: 'Firearm', label: 'Firearm' }];
    if (type === 'EvidencePackaging') return [{ id: 'p1', value: 'Box', label: 'Box' }];
    return [];
  });
});

describe('Take into evidence on the Property card', () => {
  it('is offered on a seized item of an approved report, never on a stolen one', async () => {
    await show();
    const seized = await screen.findByRole('listitem', { name: /Item 1/ });
    expect(await within(seized).findByRole('button', { name: /Take into evidence/ })).toBeInTheDocument();
    const stolen = screen.getByRole('listitem', { name: /Item 2/ });
    expect(within(stolen).queryByRole('button', { name: /Take into evidence/ })).not.toBeInTheDocument();
  });

  it('is still offered when the report’s evidence could not be read (the server refuses an item already held)', async () => {
    answers.set('GET /api/v1/evidence', () => new ApiProblem(500, { code: 'server-error', status: 500 }));
    await show();
    const seized = await screen.findByRole('listitem', { name: /Item 1/ });
    expect(await within(seized).findByRole('button', { name: /Take into evidence/ })).toBeInTheDocument();
  });

  it('sends what the officer chose, and then shows the item’s tag in place of the button', async () => {
    const u = userEvent.setup();
    answers.set('POST /api/v1/evidence', () => {
      answers.set(
        'GET /api/v1/evidence',
        evidenceList([aListItem({ tagNumber: 'E26-00050', reportItemNumber: 1, status: 'Submitted' })]),
      );
      return { id: 'ev-item', tagNumber: 'E26-00050', eventId: 'e1', version: 1 };
    });
    const { container } = await show();
    await u.click(await screen.findByRole('button', { name: /Take into evidence/ }));
    expect(screen.getByRole('heading', { name: 'Take item 1 into evidence' })).toHaveFocus();
    await choose(u, /Held as/, 'Evidence');
    await choose(u, /Category/, 'Firearm');
    await choose(u, /Submit it into/, 'A drop locker');
    await choose(u, /Drop locker/, 'Main property room / Drop lockers (MAIN-DROP)');
    await choose(u, /Seized under/, 'An offense involving a weapon');
    expect((await axe(container)).violations).toEqual([]);
    await u.click(screen.getByRole('button', { name: 'Take into evidence' }));

    await waitFor(() => expect(sent.some((s) => s.method === 'POST')).toBe(true));
    expect(sent.find((s) => s.method === 'POST')?.init.body).toEqual({
      ownerType: 'Incident',
      ownerId: 'inc-1',
      entryId: 'inv-1',
      custodyReason: 'Evidence',
      categoryCode: 'Firearm',
      values: {
        quantity: 1,
        packagingCode: null,
        sealNumber: null,
        currencyAmount: null,
        grossWeight: null,
        weightUnit: null,
      },
      dropOffLocationId: 'loc-drop',
      custodianUserId: null,
      witnessUserId: null,
      seizureBasis: 'WeaponOffense',
      isFromPawnshop: null,
      prePrintedTag: null,
      occurredAt: null,
      reason: null,
      notes: null,
    });
    expect(await screen.findByText('Item 1 taken into evidence: tag E26-00050.')).toBeInTheDocument();
    const seized = screen.getByRole('listitem', { name: /Item 1/ });
    expect(await within(seized).findByText('tag E26-00050')).toBeInTheDocument();
    expect(within(seized).queryByRole('button', { name: /Take into evidence/ })).not.toBeInTheDocument();
  });

  it('puts the server’s refusal on the field it is about', async () => {
    const u = userEvent.setup();
    answers.set(
      'POST /api/v1/evidence',
      () =>
        new ApiProblem(422, {
          code: 'evidence.witness.required',
          status: 422,
          detail: 'Firearms are witnessed at intake: name the witness.',
        }),
    );
    await show();
    await u.click(await screen.findByRole('button', { name: /Take into evidence/ }));
    await choose(u, /Held as/, 'Evidence');
    await choose(u, /Category/, 'Firearm');
    await choose(u, /Submit it into/, 'The hands of a custodian');
    await choose(u, /Custodian/, 'Terry Technician');
    await u.click(screen.getByRole('button', { name: 'Take into evidence' }));
    const summary = await screen.findByRole('alert');
    expect(within(summary).getByText(/Firearms are witnessed at intake/)).toBeInTheDocument();
  });

  it('says first what the officer must still choose, and sends nothing', async () => {
    const u = userEvent.setup();
    await show();
    await u.click(await screen.findByRole('button', { name: /Take into evidence/ }));
    await u.click(screen.getByRole('button', { name: 'Take into evidence' }));
    const summary = await screen.findByRole('alert');
    expect(within(summary).getByText(/Choose why the agency holds it/)).toBeInTheDocument();
    expect(within(summary).getByText(/Choose the category/)).toBeInTheDocument();
    expect(within(summary).getByText(/Choose where it goes/)).toBeInTheDocument();
    expect(sent.some((s) => s.method === 'POST')).toBe(false);
  });
});
