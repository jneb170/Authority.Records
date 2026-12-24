// The scan station with the session and the HTTP client replaced: a keyboard wedge types each tag and Enter, a location's
// label chooses the act's location, the batch is sent by tag, and a refused batch marks each tag refused and records none.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { aListItem, aTagOnlyItem, locations, people, settings } from './testEvidence';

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

const answers = new Map<string, unknown>();
const sent: { method: string; path: string; init: { body?: unknown } }[] = [];
const reply = (method: string) => (path: string, init: { body?: unknown }) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  const data = typeof answer === 'function' ? (answer as (i: unknown) => unknown)(init) : answer;
  if (data instanceof Error) return Promise.reject(data);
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

const { ScanStationScreen } = await import('./ScanStationScreen');
const { ApiProblem } = await import('../../api/problems');

const inLocker = (tag: string, id: string) =>
  aListItem({
    id,
    tagNumber: tag,
    status: 'Submitted',
    locationId: 'loc-drop',
    locationPath: 'Main property room / Drop lockers',
  });

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ScanStationScreen />
    </QueryClientProvider>,
  );
}

const tagField = () => screen.getByRole('textbox', { name: /Scan or type a tag/ });
const scanned = () => within(screen.getByRole('list', { name: 'Tags scanned' })).getAllByRole('listitem');

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  session.permissions = ['evidence.read', 'evidence.intake', 'evidence.custody', 'picklist.read'];
  answers.set('GET /api/v1/evidence-locations', locations);
  answers.set('GET /api/v1/evidence/people', people);
  answers.set('GET /api/v1/picklists/{type}', []);
  answers.set('GET /api/v1/evidence/by-tag/{tag}', (init: unknown) => {
    const tag = (init as { params: { path: { tag: string } } }).params.path.tag;
    if (tag === 'E26-1001') return inLocker(tag, 'id-1');
    if (tag === 'E26-1002') return inLocker(tag, 'id-2');
    if (tag === 'E26-1077') return aTagOnlyItem({ tagNumber: tag });
    return new ApiProblem(404, { code: 'not-found', status: 404, detail: 'Not found' });
  });
});

describe('ScanStationScreen', () => {
  it('starts in the tag field, and reads each scan on Enter, upper-cased, each tag once', async () => {
    const u = userEvent.setup();
    const { container } = show();
    expect(tagField()).toHaveFocus();
    await u.keyboard('e26-1001{Enter}E26-1002{Enter}E26-1001{Enter}');
    expect(screen.getByRole('status')).toHaveTextContent('Tag E26-1001 scanned, already in the list; 2 in the list.');
    await u.keyboard('NOPE-9{Enter}');
    expect(scanned()).toHaveLength(3);
    expect(await screen.findAllByText('Main property room / Drop lockers, waiting to be accepted')).toHaveLength(2);
    expect(await screen.findByText('No item you can open has this tag.')).toBeInTheDocument();
    // Said for whoever cannot see the list: the last scan, the count, and the tags nobody may open.
    expect(screen.getByRole('status')).toHaveTextContent('Tag NOPE-9 scanned; 3 in the list, 1 not found.');
    expect(tagField()).toHaveValue('');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says of a tag under a legal hold that, and its shelf', async () => {
    const u = userEvent.setup();
    show();
    await u.keyboard('E26-1077{Enter}');
    expect(await screen.findByText('Legal hold')).toBeInTheDocument();
    expect(scanned()[0]).toHaveTextContent('Main property room / General shelving');
    // The server takes no time for it, so the act's time says to leave it blank, while the list has such a tag.
    const note = /Leave it blank with a tag under a legal hold on the list\./;
    expect(screen.getByText(note)).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Remove tag E26-1077' }));
    expect(screen.queryByText(note)).not.toBeInTheDocument();
  });

  it('reads a pasted list of tags, one a line', async () => {
    show();
    fireEvent.paste(tagField(), { clipboardData: { getData: () => 'E26-1001\nE26-1002\n' } });
    await waitFor(() => expect(scanned()).toHaveLength(2));
  });

  it('accepts the tags scanned into the location whose label was scanned, and starts afresh', async () => {
    const u = userEvent.setup();
    answers.set('POST /api/v1/evidence/custody-events', {
      items: [
        { itemId: 'id-1', tagNumber: 'E26-1001', eventId: 'e1', kind: 'Accepted', sequence: 2, version: 2 },
        { itemId: 'id-2', tagNumber: 'E26-1002', eventId: 'e2', kind: 'Accepted', sequence: 2, version: 2 },
      ],
    });
    show();
    await u.keyboard('E26-1001{Enter}E26-1002{Enter}LOC:MAIN-GEN{Enter}');
    expect(await screen.findByText(/Location label scanned: MAIN-GEN\./)).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByRole('button', { name: /Storage location/ })).toHaveTextContent('General shelving'),
    );
    await u.click(screen.getByRole('button', { name: /\bSeal\b/ }));
    await u.click(await screen.findByRole('option', { name: 'Intact' }));
    const lookups = () => sent.filter((s) => s.path === '/api/v1/evidence/by-tag/{tag}').length;
    const looked = lookups();
    await u.click(screen.getByRole('button', { name: 'Accept into storage (2 items)' }));
    await waitFor(() => expect(sent.some((s) => s.method === 'POST')).toBe(true));
    expect(sent.find((s) => s.method === 'POST')?.init.body).toMatchObject({
      kind: 'Accepted',
      tags: ['E26-1001', 'E26-1002'],
      locationId: 'loc-gen',
      sealIntact: true,
    });
    expect(await screen.findByText('2 items accepted into storage: E26-1001, E26-1002.')).toBeInTheDocument();
    expect(screen.getByText('No tag scanned yet.')).toBeInTheDocument();
    expect(tagField()).toHaveFocus();
    // The list is cleared, so the tags just recorded are not looked up again.
    expect(lookups()).toBe(looked);
  });

  it('marks each tag a refused batch names, keeps the list, and records nothing', async () => {
    const u = userEvent.setup();
    answers.set(
      'POST /api/v1/evidence/custody-events',
      () =>
        new ApiProblem(422, {
          code: 'evidence.batch.refused',
          status: 422,
          detail: 'Nothing was recorded: E26-1002 was refused. A custodian does not accept their own submission.',
          refusals: [
            {
              item: 'E26-1002',
              code: 'evidence.accept.own',
              message: 'A custodian does not accept their own submission.',
            },
          ],
        } as never),
    );
    show();
    await u.keyboard('E26-1001{Enter}E26-1002{Enter}LOC:MAIN-GEN{Enter}');
    await waitFor(() =>
      expect(screen.getByRole('button', { name: /Storage location/ })).toHaveTextContent('General shelving'),
    );
    await u.click(screen.getByRole('button', { name: /\bSeal\b/ }));
    await u.click(await screen.findByRole('option', { name: 'Intact' }));
    await u.click(screen.getByRole('button', { name: 'Accept into storage (2 items)' }));
    expect(await screen.findByText('Refused: A custodian does not accept their own submission.')).toBeInTheDocument();
    expect(scanned()).toHaveLength(2);
    // Announced, naming the refused tag, not only marked in the list.
    expect(screen.getByRole('alert')).toHaveTextContent('Nothing was recorded: E26-1002 was refused.');
    // A changed list is a new batch: the marks go.
    await u.click(tagField());
    await u.keyboard('E26-1003{Enter}');
    await waitFor(() => expect(screen.queryByText(/^Refused:/)).not.toBeInTheDocument());
  });

  it('says a tag is needed before anything is sent', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Accept into storage' }));
    expect(await screen.findByText('Scan or type at least one tag.')).toBeInTheDocument();
    expect(sent.some((s) => s.method === 'POST')).toBe(false);
  });

  it('starts each act afresh: a seal chosen for one act is not shown under the next', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /\bSeal\b/ }));
    await u.click(await screen.findByRole('option', { name: 'Intact' }));
    expect(screen.getByRole('button', { name: /\bSeal\b/ })).toHaveTextContent('Intact');
    await u.click(screen.getByRole('button', { name: /\bAct\b/ }));
    await u.click(await screen.findByRole('option', { name: 'Check in' }));
    expect(screen.getByRole('button', { name: /\bSeal\b/ })).not.toHaveTextContent('Intact');
  });

  // Each act's request, as the server reads it: who or what it goes to, and nothing another act would have sent.
  describe('sends each act with what it names', () => {
    const recorded = (init: unknown) => {
      const body = (init as { body: { kind: string; tags: string[] } }).body;
      return {
        items: body.tags.map((tag, i) => ({
          itemId: `id-${i}`,
          tagNumber: tag,
          eventId: `e${i}`,
          kind: body.kind,
          sequence: 3,
          version: 3,
        })),
      };
    };
    beforeEach(() => {
      answers.set('POST /api/v1/evidence/custody-events', recorded);
      answers.set('GET /api/v1/picklists/{type}', (init: unknown) => {
        const type = (init as { params: { path: { type: string } } }).params.path.type;
        if (type === 'EvidenceExternalParty') return [{ id: 'x1', value: 'LAB', label: 'State crime laboratory' }];
        if (type === 'EvidenceCheckoutPurpose') return [{ id: 'x2', value: 'ANALYSIS', label: 'Laboratory analysis' }];
        return [];
      });
    });
    const choose = async (u: ReturnType<typeof userEvent.setup>, field: RegExp, option: string) => {
      await u.click(screen.getByRole('button', { name: field }));
      await u.click(await screen.findByRole('option', { name: option }));
    };
    const textbox = (name: RegExp) => screen.getByRole('textbox', { name });
    const posted = async () => {
      await waitFor(() => expect(sent.some((s) => s.method === 'POST')).toBe(true));
      return sent.find((s) => s.method === 'POST')?.init.body as Record<string, unknown>;
    };

    it('a checkout to an outside party: the party, the person, their reference, the purpose and the due date', async () => {
      const u = userEvent.setup();
      show();
      await u.keyboard('E26-1001{Enter}');
      await choose(u, /\bAct\b/, 'Check out');
      await choose(u, /Goes to/, 'An outside party (a laboratory, a court)');
      await choose(u, /Outside party/, 'State crime laboratory');
      await u.type(textbox(/Person receiving it/), 'Lee Analyst');
      await u.type(textbox(/Their badge or ID number/), 'B-12');
      await u.type(textbox(/Their reference/), 'L-99');
      await choose(u, /Purpose/, 'Laboratory analysis');
      await u.type(screen.getByLabelText(/Due back/), '2030-01-15');
      await u.click(screen.getByRole('button', { name: 'Check out' }));
      const body = await posted();
      expect(body).toMatchObject({
        kind: 'CheckedOut',
        tags: ['E26-1001'],
        party: { partyCode: 'LAB', personName: 'Lee Analyst', personNumber: 'B-12' },
        externalReference: 'L-99',
        purposeCode: 'ANALYSIS',
        dueOn: '2030-01-15',
      });
      expect(body).not.toHaveProperty('userId');
    });

    it('a hand-over to another user: that user only, keeping the checkout’s purpose and due date', async () => {
      const u = userEvent.setup();
      show();
      await u.keyboard('E26-1001{Enter}');
      await choose(u, /\bAct\b/, 'Hand over');
      await choose(u, /Goes to/, 'Another user of the agency');
      await choose(u, /Person it goes to/, 'Ivy Investigator');
      await u.click(screen.getByRole('button', { name: 'Hand over' }));
      const body = await posted();
      expect(body).toMatchObject({ kind: 'HandedOver', tags: ['E26-1001'], userId: 'inv' });
      for (const key of ['party', 'dueOn', 'purposeCode', 'externalReference']) expect(body).not.toHaveProperty(key);
    });

    it.each([
      ['Reject (send back)', 'Rejected', 'Wrong package'],
      ['Report missing', 'ReportedMissing', 'Shelf B4'],
    ])('%s: the reason it needs', async (label, kind, reason) => {
      const u = userEvent.setup();
      show();
      await u.keyboard('E26-1001{Enter}');
      await choose(u, /\bAct\b/, label);
      await u.click(screen.getByRole('button', { name: label }));
      expect((await screen.findAllByText(/^Say (why|where)/)).length).toBeGreaterThan(0);
      expect(sent.some((s) => s.method === 'POST')).toBe(false);
      await u.type(textbox(/Reason/), reason);
      await u.click(screen.getByRole('button', { name: label }));
      expect(await posted()).toMatchObject({ kind, tags: ['E26-1001'], reason });
    });

    it('an extended checkout: the new due date only', async () => {
      const u = userEvent.setup();
      show();
      await u.keyboard('E26-1001{Enter}');
      await choose(u, /\bAct\b/, 'Extend the checkout');
      await u.type(screen.getByLabelText(/New due date/), '2030-02-01');
      await u.click(screen.getByRole('button', { name: 'Extend the checkout' }));
      const body = await posted();
      expect(body).toMatchObject({ kind: 'CheckoutExtended', tags: ['E26-1001'], dueOn: '2030-02-01' });
      for (const key of ['userId', 'party', 'purposeCode', 'locationId']) expect(body).not.toHaveProperty(key);
    });
  });

  it('prints the labels of the tags scanned, and the receipt of a hand-over just recorded', async () => {
    const u = userEvent.setup();
    session.permissions = [...session.permissions, 'records.print'];
    answers.set('POST /api/v1/evidence/custody-events', {
      items: [{ itemId: 'id-1', tagNumber: 'E26-1001', eventId: 'e7', kind: 'HandedOver', sequence: 5, version: 5 }],
    });
    show();
    await u.keyboard('E26-1001{Enter}');
    await u.click(await screen.findByRole('button', { name: 'Print its label' }));
    await waitFor(() => expect(saved).toEqual(['evidence-labels.pdf']));
    const choose = async (label: RegExp, option: string) => {
      await u.click(screen.getByRole('button', { name: label }));
      await u.click(await screen.findByRole('option', { name: option }));
    };
    await choose(/\bAct\b/, 'Hand over');
    await choose(/Goes to/, 'Another user of the agency');
    await choose(/Person it goes to/, 'Ivy Investigator');
    await u.click(screen.getByRole('button', { name: 'Hand over' }));
    await u.click(await screen.findByRole('button', { name: 'Print the receipt' }));
    await waitFor(() => expect(saved).toHaveLength(2));
    expect(sent.find((s) => s.path === '/api/v1/evidence/receipts')?.init.body).toEqual({
      handOffs: [{ itemId: 'id-1', eventId: 'e7' }],
    });
  });

  it('offers an officer only the acts their permissions allow', async () => {
    const u = userEvent.setup();
    session.permissions = ['evidence.read', 'evidence.intake'];
    show();
    await u.click(await screen.findByRole('button', { name: /\bAct\b/ }));
    const options = (await screen.findAllByRole('option')).map((o) => o.textContent);
    expect(options).toEqual(['Hand over', 'Record its return', 'Withdraw the hand-off']);
  });
});
