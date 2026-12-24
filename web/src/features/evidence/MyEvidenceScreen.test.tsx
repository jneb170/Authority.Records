// My evidence with the session and the HTTP client replaced: what waits on the user comes first, each group says when it is
// empty, and the header counts what waits.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { aListItem, anEvent, anItem, aTagOnlyItem, settings } from './testEvidence';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
}));
const session = { userId: 'inv', permissions: ['evidence.read', 'evidence.intake'] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => session,
  hasPermission: (u: typeof session, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
const confirmed: unknown[] = [];
const answers = new Map<string, unknown>();
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: {
    GET: (path: string, init?: { params?: { path?: { id: string } } }) =>
      Promise.resolve({
        data: answers.get(init?.params?.path ? `${path} ${init.params.path.id}` : path) ?? [],
        response: new Response(null, { status: 200 }),
      }),
    POST: (_: string, init: { body: { itemId: string } }) => {
      confirmed.push(init.body);
      return init.body.itemId === 'id-2'
        ? Promise.reject(new ApiProblem(422, { code: 'evidence.on-hold', detail: 'A hold was placed on it since.' }))
        : Promise.resolve({ data: {}, response: new Response(null, { status: 200 }) });
    },
  },
}));

const { ApiProblem } = await import('../../api/problems');
const { MyEvidenceScreen } = await import('./MyEvidenceScreen');

it('lists what waits on the user first, with every group’s count, and says when a group is empty', async () => {
  answers.set('/api/v1/evidence/mine', {
    toReceive: [
      aListItem({
        status: 'InTransit',
        locationId: null,
        locationPath: null,
        holderUserId: 'tech',
        holderUserName: 'Terry Technician',
        pendingReceiverUserId: 'inv',
      }),
    ],
    toWitness: [],
    toAccept: [],
    // One from a report sealed since they took it.
    holding: [aTagOnlyItem({ locationId: null, locationPath: null })],
    submitted: [aListItem({ id: 'id-2', tagNumber: 'E26-00050', status: 'Submitted' })],
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const { container } = render(
    <QueryClientProvider client={client}>
      <MyEvidenceScreen />
    </QueryClientProvider>,
  );
  expect(await screen.findByText('1 item waits for you')).toBeInTheDocument();
  const headings = screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent);
  expect(headings).toEqual([
    'On its way to you (1)',
    'Waiting for you as witness (0)',
    'Handed to you to accept (0)',
    'In your hands (1)',
    'Your submissions not yet accepted (1)',
  ]);
  const inHand = screen.getByRole('grid', { name: 'In your hands' });
  expect(within(inHand).getByText('Legal hold')).toBeInTheDocument();
  expect(within(inHand).getByText('Not on a shelf')).toBeInTheDocument();
  const onItsWay = screen.getByRole('grid', { name: 'On its way to you' });
  expect(within(onItsWay).getByText('On its way to you from Terry Technician')).toBeInTheDocument();
  expect(screen.getByText('No submission is handed to you.')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('confirms the destructions the witness ticks, one by one, and lists the one refused', async () => {
  const u = userEvent.setup();
  const destroyed = { disposedKind: 'Destroyed', pendingWitnessUserId: 'inv' };
  answers.set('/api/v1/evidence/mine', {
    toReceive: [],
    toWitness: [
      aListItem({ id: 'id-1', tagNumber: 'E26-00001', ...destroyed }),
      aListItem({ id: 'id-2', tagNumber: 'E26-00002', ...destroyed }),
      aListItem({ id: 'id-3', tagNumber: 'E26-00003', ...destroyed }),
      // An intake waiting for its witness is confirmed on its own page, by what was counted.
      aListItem({ id: 'id-4', tagNumber: 'E26-00004', status: 'Submitted', pendingWitnessUserId: 'inv' }),
    ],
    toAccept: [],
    holding: [],
    submitted: [],
  });
  for (const id of ['id-1', 'id-2', 'id-3']) {
    answers.set(`/api/v1/evidence/{id} ${id}`, anItem({ id, ...destroyed, pendingWitnessEventId: `ev-${id}` }));
    answers.set(`/api/v1/evidence/{id}/chain ${id}`, {
      events: [
        anEvent({ id: 'intake' }),
        anEvent({ id: `ev-${id}`, kind: 'Destroyed', recordedByName: 'Terry Technician', reason: `Burned, ${id}` }),
      ],
    });
  }
  const { container } = render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MyEvidenceScreen />
    </QueryClientProvider>,
  );
  const group = await screen.findByRole('group', { name: 'Destructions you watched' });
  expect(within(group).getAllByRole('checkbox')).toHaveLength(3);
  // Nothing is ticked for the witness.
  expect(within(group).getByRole('button', { name: 'Confirm as witness' })).toBeDisabled();
  await u.click(within(group).getByRole('checkbox', { name: 'E26-00001' }));
  // What was recorded is read before it can be confirmed.
  const recorded = await within(group).findByRole('group', { name: 'What was recorded of E26-00001' });
  expect(recorded).toHaveTextContent(/recorded by Terry Technician/);
  expect(recorded).toHaveTextContent('Reason: Burned, id-1');
  await u.click(within(group).getByRole('checkbox', { name: 'E26-00002' }));
  await u.click(within(group).getByRole('checkbox', { name: 'E26-00003' }));
  await within(group).findByRole('group', { name: 'What was recorded of E26-00003' });
  // Set aside and recorded again since it was read: not the act the witness read, so it is not confirmed.
  answers.set(`/api/v1/evidence/{id} id-3`, anItem({ id: 'id-3', ...destroyed, pendingWitnessEventId: 'ev-again' }));
  expect((await axe(container)).violations).toEqual([]);
  await u.click(within(group).getByRole('button', { name: 'Confirm 3 destructions as witness' }));
  expect(await screen.findByText('1 destruction confirmed')).toBeInTheDocument();
  expect(screen.getByText(/A hold was placed on it since/)).toHaveTextContent('E26-00002');
  expect(screen.getByText(/What was recorded has changed since you read it/)).toHaveTextContent('E26-00003');
  expect(confirmed).toEqual([
    { itemId: 'id-1', eventId: 'ev-id-1', occurredAt: null, reason: null },
    { itemId: 'id-2', eventId: 'ev-id-2', occurredAt: null, reason: null },
  ]);
});
