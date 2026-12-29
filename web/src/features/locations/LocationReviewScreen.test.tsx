// The review queue and Verify, with the API itself replaced: why each location is listed, where Verify is offered, and that a verification
// takes the record's lock, sends the version that was read and lets the lock go.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { Location, ReviewQueueItem, ReviewQueuePage } from './api';

const navigate = vi.fn();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/locations">{children}</a>,
  useNavigate: () => navigate,
  useMatch: () => undefined,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['location.read', 'location.write'] }),
  hasPermission: () => true,
}));
const { LocationReviewScreen } = await import('./LocationReviewScreen');
const { verifyLocation } = await import('./api');
const { afterVerifying } = await import('./reviewReasons');

const place = (n: number, over: Partial<Location> = {}) =>
  ({
    id: `id-${n}`,
    recordNumber: n,
    streetLine: `${n} Main St`,
    streetAddress: 'Main',
    city: 'Plano',
    version: `v-${n}`,
    isLocked: false,
    ...over,
  }) as Location;
const row = (n: number, ...reasons: string[]): ReviewQueueItem => ({ location: place(n), reasons });

let queue: ReviewQueueItem[] = [];
let refuses = false;
let holder: string | undefined;
const steps: string[] = [];
const asked: unknown[] = [];
const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status < 400 ? 'application/json' : 'application/problem+json' },
  });
beforeEach(() => {
  queue = [row(1, 'NoteLapsed'), row(2, 'Unverified', 'NoteDue'), row(3, 'OutsideAreas')];
  refuses = false;
  holder = undefined;
  steps.length = 0;
  asked.length = 0;
  vi.stubGlobal('fetch', async (input: Request | string) => {
    const { pathname } = new URL(typeof input === 'string' ? input : input.url, 'http://x');
    if (typeof input !== 'string' && input.method === 'GET' && pathname.endsWith('/lock'))
      return json({ isLocked: Boolean(holder), lockedBy: holder ? { userId: holder, displayName: null } : null });
    if (typeof input === 'string' || input.method === 'GET') return json({ headerName: 'X-Token', requestToken: 't' });
    if (pathname.endsWith('/review-queue')) {
      asked.push(await input.clone().json());
      return json({ items: queue, pageNumber: 1, pageSize: 50, totalCount: queue.length });
    }
    steps.push(`${input.method} ${pathname.replace('/api/v1/locations/', '')}`);
    if (pathname.endsWith('/verify')) {
      steps.push(JSON.stringify(await input.clone().json()));
      if (refuses) return json({ status: 409, code: 'concurrency', detail: 'It was changed.' }, 409);
      queue = queue.filter((i) => i.location.id !== 'id-3');
      return json({ ...place(3), verificationStatus: 'Verified' });
    }
    return pathname.endsWith('/lock') && input.method === 'POST' ? json({}) : new Response(null, { status: 204 });
  });
});

function mount(show?: 'notes' | 'areas') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <LocationReviewScreen search={{ show }} />
    </QueryClientProvider>,
  );
}

it('says why each location is listed and what settles it, offers Verify only where it does, and passes axe', async () => {
  const { container } = mount();
  expect(await screen.findByText(/Hazard note out of view/)).toBeInTheDocument();
  expect(screen.getAllByText('review it or remove it')).toHaveLength(2);
  expect(screen.getAllByRole('button', { name: /^Verify/ }).map((b) => b.getAttribute('aria-label'))).toEqual([
    'Verify 2 Main St',
    'Verify 3 Main St',
  ]);
  // The reader may be one who may not open the report behind a row.
  expect(container.textContent).not.toMatch(/report/i);
  expect((await axe(container)).violations).toEqual([]);
});

it('shows the coordinate text that nobody could read, as it is recorded', async () => {
  queue = [
    { location: place(4, { legacyCoordinatesText: 'past the 2nd gate' }), reasons: ['CoordinatesUnreadable'] },
    { location: place(5, { legacyCoordinatesText: 'by the bridge' }), reasons: ['Unverified'] },
  ];
  const { container } = mount();
  expect(await screen.findByText('past the 2nd gate')).toBeInTheDocument();
  expect(container).toHaveTextContent('Its coordinates cannot be read, recorded as past the 2nd gate: give the point, or take the text away');
  expect(container).not.toHaveTextContent('by the bridge');
  expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
});

it('asks for a tab’s own reasons', async () => {
  mount('areas');
  await waitFor(() => expect(asked).toEqual([{ reasons: ['NoCoordinates', 'OutsideAreas'], page: 1, pageSize: 50 }]));
});

it('Verify takes the lock, confirms the version that was read and lets the lock go; the row leaves', async () => {
  mount();
  await userEvent.click(await screen.findByRole('button', { name: 'Verify 3 Main St' }));
  expect(await screen.findByText('3 Main St verified.')).toBeInTheDocument();
  expect(steps).toEqual(['POST id-3/lock', 'POST id-3/verify', '{"expectedVersion":"v-3"}', 'DELETE id-3/lock']);
  await waitFor(() => expect(screen.queryByRole('button', { name: 'Verify 3 Main St' })).not.toBeInTheDocument());
});

it('a location changed meanwhile is not verified: the refusal shows, the lock is let go and the queue read again', async () => {
  refuses = true;
  mount();
  await userEvent.click(await screen.findByRole('button', { name: 'Verify 3 Main St' }));
  expect(await screen.findByText(/It was changed\./)).toBeInTheDocument();
  expect(steps.at(-1)).toBe('DELETE id-3/lock');
  await waitFor(() => expect(asked).toHaveLength(2));
});

it('leaves the lock that this user took in another tab after the list was read', async () => {
  holder = 'me';
  await verifyLocation(place(3), 'me');
  expect(steps).not.toContain('DELETE id-3/lock');
});

it('a verified location stays for what verifying does not settle', () => {
  const page = { items: queue, pageNumber: 1, pageSize: 50, totalCount: 3 } as ReviewQueuePage;
  const kept = afterVerifying(page, place(2), undefined);
  expect(kept.items[1]?.reasons).toEqual(['NoteDue']);
  expect(kept.totalCount).toBe(3);
  const gone = afterVerifying(page, place(2), ['Unverified']);
  expect(gone.items.map((i) => i.location.recordNumber)).toEqual([1, 3]);
});
