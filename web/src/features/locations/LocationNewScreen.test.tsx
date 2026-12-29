// The new location's search before create (roadmap 1.12 PR 8a), with the API itself replaced: when the index is asked, what the panel
// and the review show, and what "Create anyway" says was looked at.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { LocationMatch, LocationRequest } from './api';

const user = { userId: 'me', permissions: ['location.read', 'location.write', 'location.delete'] };
const navigate = vi.fn(() => Promise.resolve());
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/locations">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
  useNavigate: () => navigate,
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: { state: 'TX' }, error: null }) }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('./map/LocationMap', () => ({ LocationMapSection: () => null }));

const { LocationNewScreen } = await import('./LocationNewScreen');

const match = (n: number, isDeleted = false) =>
  ({
    locationId: `id-${n}`,
    recordNumber: n,
    kind: 'Address',
    streetLine: `${n} Main St`,
    unit: null,
    city: 'Plano',
    placeNames: [],
    isDeleted,
    strength: 3,
    evidence: [],
  }) as unknown as LocationMatch;

let matches: LocationMatch[] = [];
let answer: Promise<void> | undefined;
let refuses = false;
let asked = 0;
const sent: LocationRequest[] = [];
const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status < 400 ? 'application/json' : 'application/problem+json' },
  });

beforeEach(() => {
  matches = [];
  answer = undefined;
  refuses = false;
  asked = 0;
  sent.length = 0;
  navigate.mockClear();
  vi.stubGlobal('fetch', async (input: Request | string) => {
    const url = typeof input === 'string' ? input : input.url;
    if (typeof input !== 'string' && url.endsWith('/locations/matches')) {
      asked += 1;
      await answer;
      return json(matches);
    }
    if (typeof input !== 'string' && url.endsWith('/api/v1/locations')) {
      sent.push((await input.clone().json()) as LocationRequest);
      // An answer comes after what the click itself set off, as over a network.
      await new Promise((resolve) => setTimeout(resolve, 20));
      if (refuses && sent.length === 1) return json({ status: 409, code: 'location.possible-duplicate', matches }, 409);
      return json({ id: 'id-999', recordNumber: 999, streetAddress: 'Main' }, 201);
    }
    return url.includes('/picklists/') ? json([]) : json({ headerName: 'X-Token', requestToken: 't' });
  });
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

async function enterAddress() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <LocationNewScreen />
    </QueryClientProvider>,
  );
  await userEvent.type(await screen.findByRole('textbox', { name: /Street name/ }), 'Main');
  await userEvent.type(screen.getByRole('textbox', { name: /^City/ }), 'Plano');
  await userEvent.tab();
}

describe('LocationNewScreen', () => {
  it('asks the index once for a place, and not again because it was created', async () => {
    matches = [match(1)];
    await enterAddress();
    await screen.findByRole('region', { name: 'May already be in the index' });
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(asked).toBe(1);
  });

  it('sends the form from the bar at the bottom, and asks the keyboard for a capital on each word of a street', async () => {
    await enterAddress();
    const street = screen.getByRole('textbox', { name: /Street name/ });
    expect(street).toHaveAttribute('autocapitalize', 'words');
    expect(street).toHaveAttribute('spellcheck', 'false');
    const save = screen.getByRole<HTMLButtonElement>('button', { name: 'Save' });
    expect(screen.getByRole('group', { name: 'Save the location' })).toContainElement(save);
    expect(save.form).toBe((street as HTMLInputElement).form);
  });

  it('says how many it found in the line that said it was looking', async () => {
    matches = [match(1), match(2)];
    let release = () => {};
    answer = new Promise((resolve) => (release = resolve));
    await enterAddress();
    const line = await screen.findByText('Looking for this place in the index…');
    release();
    await waitFor(() => expect(line).toHaveTextContent('2 locations look like this one.'));
    expect(line).toBeInTheDocument();
  });

  it('moves the focus to the first location "Show all" adds, with a deleted one among those before it', async () => {
    matches = [match(1, true), match(2), match(3), match(4), match(5)];
    await enterAddress();
    await userEvent.click(await screen.findByRole('button', { name: 'Show all 5' }));
    await waitFor(() => expect(document.activeElement).toHaveTextContent('4 Main St'));
    expect(document.activeElement).not.toHaveTextContent('5 Main St');
  });

  it('shows every location that stopped the create, so that the tick is for ones that were seen', async () => {
    matches = [1, 2, 3, 4, 5].map((n) => match(n));
    refuses = true;
    await enterAddress();
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    const review = await screen.findByRole('region', { name: 'Is it one of these?' });
    expect(within(review).getAllByRole('link')).toHaveLength(5);
    await userEvent.click(within(review).getByRole('checkbox'));
    await userEvent.click(within(review).getByRole('button', { name: 'Create anyway' }));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]?.confirmedDifferentFrom).toEqual(['id-1', 'id-2', 'id-3', 'id-4', 'id-5']);
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(asked).toBe(1);
  });

  it('ends the review once another place is typed, and leaves the focus alone when the first is typed again', async () => {
    matches = [match(1)];
    refuses = true;
    await enterAddress();
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByRole('region', { name: 'Is it one of these?' });
    const city = screen.getByRole('textbox', { name: /^City/ });
    for (const name of ['Allen', 'Plano']) {
      await userEvent.clear(city);
      await userEvent.type(city, name);
      await userEvent.tab();
      await screen.findByRole('region', { name: 'May already be in the index' });
      expect(screen.queryByRole('region', { name: 'Is it one of these?' })).not.toBeInTheDocument();
    }
    expect(screen.getByRole('heading', { name: 'May already be in the index' })).not.toHaveFocus();
  });

  it('asks again for a place whose match was restored, not the kept answer that says it is deleted', async () => {
    matches = [match(1, true)];
    await enterAddress();
    await userEvent.click(await screen.findByRole('button', { name: 'Restore location #1' }));
    await screen.findByText(/Restored\. Open it/);
    expect(asked).toBe(1);
    matches = [match(1)];
    const city = screen.getByRole('textbox', { name: /^City/ });
    for (const name of ['Allen', 'Plano']) {
      await userEvent.clear(city);
      await userEvent.type(city, name);
      await userEvent.tab();
    }
    await waitFor(() => expect(asked).toBe(3));
    expect(await screen.findByRole('link', { name: /1 Main St/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Restore/ })).not.toBeInTheDocument();
  });
});
