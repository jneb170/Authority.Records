// My evidence with the session and the HTTP client replaced: what waits on the user comes first, each group says when it is
// empty, and the header counts what waits.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { aListItem, settings } from './testEvidence';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
}));
const session = { userId: 'inv', permissions: ['evidence.read', 'evidence.intake'] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => session,
  hasPermission: (u: typeof session, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
const answers = new Map<string, unknown>();
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: {
    GET: (path: string) =>
      Promise.resolve({ data: answers.get(path) ?? [], response: new Response(null, { status: 200 }) }),
  },
}));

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
    holding: [],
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
    'In your hands (0)',
    'Your submissions not yet accepted (1)',
  ]);
  const onItsWay = screen.getByRole('grid', { name: 'On its way to you' });
  expect(within(onItsWay).getByText('On its way to you from Terry Technician')).toBeInTheDocument();
  expect(screen.getByText('You hold no evidence.')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});
