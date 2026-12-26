// The hazard notes on a location, with the API itself replaced: what is shown and to whom, a review at the version that was read, writing
// from a report, and a removal with its reason.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { AgencySettings } from '../../api/agency';
import type { PremiseNote, SharedPremiseNote } from './api';

const user = { userId: 'me', permissions: [] as string[] };
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
const { HazardNotes } = await import('./HazardNotes');

const note = (over: Partial<PremiseNote>) =>
  ({
    id: 'n1',
    categoryCode: 'Dog',
    category: 'Dog',
    remarks: 'Large dog.',
    sourceType: 'Officer',
    sourceOwnerType: null,
    sourceOwnerId: null,
    reviewOn: '2027-01-05',
    lapsesOn: '2027-04-05',
    state: 'Current',
    writtenAtUtc: '2026-01-05T15:00:00',
    writtenByUserId: 'me',
    version: 'v-read',
    ...over,
  }) as PremiseNote;

let notes: PremiseNote[] = [];
let shared: SharedPremiseNote[] = [];
let refusal: { status: number; code: string; detail: string } | undefined;
const calls: { method: string; path: string; body: unknown }[] = [];
const reads: string[] = [];
const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status < 400 ? 'application/json' : 'application/problem+json' },
  });

beforeEach(() => {
  user.permissions = ['location.read', 'location.write', 'picklist.read', 'arrest.read'];
  notes = [];
  shared = [];
  refusal = undefined;
  calls.length = 0;
  reads.length = 0;
  vi.stubGlobal('fetch', async (input: Request | string) => {
    const url = new URL(typeof input === 'string' ? input : input.url, 'http://x');
    const method = typeof input === 'string' ? 'GET' : input.method;
    if (method !== 'GET' && typeof input !== 'string') {
      calls.push({ method, path: url.pathname, body: await input.clone().json() });
      return refusal
        ? json(refusal, refusal.status)
        : method === 'POST'
          ? json({ id: 'new' }, 201)
          : new Response(null, { status: 204 });
    }
    if (url.pathname.endsWith('/premise-notes')) {
      reads.push(url.search);
      const past = url.searchParams.get('includePast') === 'true';
      const listed = notes.filter((n) => past || n.state === 'Current' || n.state === 'DueForReview');
      return json({ locationId: 'loc', recordNumber: 5, notes: listed, shared });
    }
    if (url.pathname.includes('/picklists/')) return json([{ id: 'p1', value: 'Dog', label: 'Dog' }]);
    if (url.pathname.endsWith('/arrests/by-number/77')) return json({ id: 'arrest-77' });
    if (url.pathname.includes('/by-number/'))
      return json({ status: 404, code: 'not-found', detail: 'Not found.' }, 404);
    return json({ headerName: 'X-Token', requestToken: 't' });
  });
});

function mount(props: { canWrite?: boolean; startsWithPast?: boolean } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const settings = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } as AgencySettings;
  const view = render(
    <QueryClientProvider client={client}>
      <HazardNotes
        locationId="loc"
        settings={settings}
        canWrite={props.canWrite ?? true}
        startsWithPast={props.startsWithPast ?? false}
      />
    </QueryClientProvider>,
  );
  return { events: userEvent.setup(), ...view };
}

it('says on one line that there is none, and offers a reader nothing to press', async () => {
  mount({ canWrite: false });
  expect(await screen.findByText('None on this place.')).toBeInTheDocument();
  expect(screen.queryByRole('button')).not.toBeInTheDocument();
  expect(screen.queryByRole('list')).not.toBeInTheDocument();
});

it('shows the agency’s own notes, and apart from them what others share; "a report" where the server names none', async () => {
  notes = [note({ sourceType: 'Report' }), note({ id: 'n2', category: 'Weapons history', state: 'DueForReview' })];
  shared = [
    {
      categoryCode: 'X',
      category: 'Bees',
      remarks: null,
      reviewOn: '2027-02-01',
      state: 'Current',
      agencyName: 'Allen PD',
    },
  ] as SharedPremiseNote[];
  const { container } = mount();
  expect(await screen.findByText('Large dog.', { selector: 'li:first-child *' })).toBeInTheDocument();
  expect(screen.getByText(/From a report · Written/)).toBeInTheDocument();
  expect(screen.getByText('Due for review')).toBeInTheDocument();
  expect(screen.getByText(/Allen PD · Review by/)).toBeInTheDocument();
  // Only what is due is asked about; another agency's note has no button at all.
  expect(screen.getAllByRole('button', { name: /^Still true/ })).toHaveLength(1);
  expect(screen.queryByRole('button', { name: /Bees/ })).not.toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('a review sends the note back as it was shown, with the version it was read at', async () => {
  notes = [note({ state: 'DueForReview' })];
  const { events } = mount();
  await events.click(await screen.findByRole('button', { name: 'Still true: Dog note' }));
  await waitFor(() => expect(screen.getByText('Dog note reviewed: still true.')).toBeInTheDocument());
  expect(calls).toEqual([
    {
      method: 'PUT',
      path: '/api/v1/locations/loc/premise-notes/n1',
      body: { categoryCode: 'Dog', remarks: 'Large dog.', expectedVersion: 'v-read' },
    },
  ]);
});

it('a note changed meanwhile is not confirmed: the refusal shows and the notes are read again', async () => {
  notes = [note({ state: 'DueForReview' })];
  refusal = { status: 409, code: 'concurrency', detail: 'The note was changed.' };
  const { events } = mount();
  await events.click(await screen.findByRole('button', { name: 'Still true: Dog note' }));
  expect(await screen.findByText(/The note was changed\./)).toBeInTheDocument();
  await waitFor(() => expect(reads).toHaveLength(2));
});

it('past notes are asked for only by whoever may write, from the start when the review queue sent them here', async () => {
  notes = [note({ state: 'Lapsed' }), note({ id: 'n2', state: 'Removed', removedReason: 'Dog moved out.' })];
  const first = mount({ canWrite: false, startsWithPast: true });
  await screen.findByText('None on this place.');
  expect(reads).toEqual(['']);
  first.unmount();
  mount({ startsWithPast: true });
  expect(await screen.findByText('Out of view: not reviewed in time')).toBeInTheDocument();
  expect(screen.getByText(/Dog moved out\./)).toBeInTheDocument();
  // A removed note stays removed.
  expect(screen.getAllByRole('button', { name: /^Remove the/ })).toHaveLength(1);
});

it('writes a note learned from an arrest, found by its number, and says when there is no such arrest', async () => {
  const { events } = mount();
  await events.click(await screen.findByRole('button', { name: 'Add a hazard note' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Add a hazard note' }));
  expect(dialog.getByText('About the place only: name no person and no report here.')).toBeInTheDocument();
  await events.click(dialog.getByRole('button', { name: 'Add note' }));
  expect(dialog.getByText('Choose the kind of hazard.')).toBeInTheDocument();
  await events.click(dialog.getByRole('button', { name: /Kind of hazard/ }));
  await events.click(await screen.findByRole('option', { name: 'Dog' }));
  await events.click(dialog.getByRole('button', { name: /Learned from/ }));
  await events.click(await screen.findByRole('option', { name: 'A report' }));
  const number = dialog.getByRole('textbox', { name: /Arrest number/ });
  await events.type(number, '78{Enter}');
  expect(await dialog.findByText('There is no arrest 78 that you can open.')).toBeInTheDocument();
  expect(calls).toEqual([]);
  await events.clear(number);
  await events.type(number, '77{Enter}');
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  expect(calls[0]?.body).toEqual({
    categoryCode: 'Dog',
    remarks: null,
    sourceType: 'Report',
    sourceOwnerType: 'Arrest',
    sourceOwnerId: 'arrest-77',
  });
});

it('a removal needs a reason and sends the version', async () => {
  notes = [note({})];
  const { events } = mount();
  await events.click(await screen.findByRole('button', { name: 'Remove the Dog note' }));
  const dialog = within(await screen.findByRole('dialog', { name: 'Remove the Dog note?' }));
  await events.click(dialog.getByRole('button', { name: 'Remove note' }));
  expect(dialog.getByText('Say why the note no longer holds.')).toBeInTheDocument();
  await events.type(dialog.getByRole('textbox'), 'Dog moved out.');
  await events.click(dialog.getByRole('button', { name: 'Remove note' }));
  await waitFor(() => expect(screen.getByText('Dog note removed.')).toBeInTheDocument());
  expect(calls[0]).toMatchObject({ method: 'DELETE', body: { reason: 'Dog moved out.', expectedVersion: 'v-read' } });
});
