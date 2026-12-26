// The new-location window over a report, with the API itself replaced: a place that is in the index already is used instead of entered
// twice, and a create says that the matches were looked at.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { LocationRequest } from './api';

vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['location.read', 'location.write'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./map/LocationMap', () => ({ LocationMapSection: () => null }));
const { NewLocationDialog } = await import('./NewLocationDialog');

const match = {
  locationId: 'id-7',
  recordNumber: 7,
  kind: 'Address',
  streetLine: '1200 Main St',
  unit: null,
  city: 'Plano',
  placeNames: [],
  isDeleted: false,
  strength: 3,
  evidence: [],
};
let live = false;
let created: unknown;
// While set, the answer to a create that was confirmed waits for it.
let createHeld: Promise<void> | undefined;
const sent: LocationRequest[] = [];
const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status < 400 ? 'application/json' : 'application/problem+json' },
  });
beforeEach(() => {
  live = false;
  created = { id: 'id-9', recordNumber: 9, streetAddress: 'Main' };
  createHeld = undefined;
  sent.length = 0;
  vi.stubGlobal('fetch', async (input: Request | string) => {
    const url = typeof input === 'string' ? input : input.url;
    if (url.endsWith('/locations/matches')) return json(live ? [match] : []);
    if (typeof input !== 'string' && url.endsWith('/api/v1/locations')) {
      const body = (await input.clone().json()) as LocationRequest;
      sent.push(body);
      await new Promise((resolve) => setTimeout(resolve, 20));
      if (body.confirmedDifferentFrom?.length) await createHeld;
      return body.confirmedDifferentFrom?.length
        ? json(created, 201)
        : json({ status: 409, code: 'location.possible-duplicate', matches: [match] }, 409);
    }
    if (url.includes('/picklists/State')) return json([{ id: 'tx', value: 'TX', label: 'Texas' }]);
    return url.includes('/picklists/') ? json([]) : json({ headerName: 'X-Token', requestToken: 't' });
  });
});

async function open() {
  const onChosen = vi.fn();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(['locations', 'list'], {});
  const outer = vi.fn((e: React.FormEvent) => e.preventDefault());
  const { unmount } = render(
    <QueryClientProvider client={client}>
      <form onSubmit={outer}>
        <NewLocationDialog typed="1200 Main" agencyState="tx" canReadPicklists onCancel={vi.fn()} onChosen={onChosen} />
      </form>
    </QueryClientProvider>,
  );
  const city = await screen.findByRole('textbox', { name: /City/ });
  await waitFor(() => expect(city).toHaveFocus());
  await userEvent.type(city, 'Plano');
  const isRefreshed = () => client.getQueryState(['locations', 'list'])?.isInvalidated;
  return { onChosen, outer, close: unmount, isRefreshed };
}

it('offers the place that is there already, before anything is created', async () => {
  live = true;
  const { onChosen } = await open();
  await userEvent.tab();
  await userEvent.click(await screen.findByRole('button', { name: 'Use this one: 1200 Main St' }));
  expect(onChosen).toHaveBeenCalledWith('id-7');
  expect(sent).toEqual([]);
});

it('asks before a create, sends which places it is not, and never submits the report under it', async () => {
  const { onChosen, outer } = await open();
  await userEvent.click(screen.getByRole('button', { name: 'Create location' }));
  await screen.findByRole('heading', { name: 'Is it one of these?' });
  expect(sent[0]).toMatchObject({ kind: 'Address', streetNumber: '1200', stateId: 'tx', checkMatches: true });
  await userEvent.click(screen.getByRole('checkbox'));
  await userEvent.click(screen.getByRole('button', { name: 'Create anyway' }));
  await waitFor(() => expect(onChosen).toHaveBeenCalledWith('id-9'));
  expect(sent[1]?.confirmedDifferentFrom).toEqual(['id-7']);
  expect(outer).not.toHaveBeenCalled();
});

it('says so when the location was created and cannot be read back, and does not create it again', async () => {
  created = { recordNumber: 9 };
  const { onChosen } = await open();
  await userEvent.click(screen.getByRole('button', { name: 'Create location' }));
  await userEvent.click(await screen.findByRole('checkbox'));
  await userEvent.click(screen.getByRole('button', { name: 'Create anyway' }));
  expect(await screen.findByText('Location 9 was created')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Create location' })).toBeDisabled();
  expect(onChosen).not.toHaveBeenCalled();
});

it('puts nothing on the report when it was cancelled while the create was under way', async () => {
  let answer = () => {};
  createHeld = new Promise<void>((resolve) => (answer = resolve));
  const { onChosen, close, isRefreshed } = await open();
  await userEvent.click(screen.getByRole('button', { name: 'Create location' }));
  await userEvent.click(await screen.findByRole('checkbox'));
  await userEvent.click(screen.getByRole('button', { name: 'Create anyway' }));
  await waitFor(() => expect(sent).toHaveLength(2));
  close();
  answer();
  // The new place is in the index all the same: the lists are read again.
  await waitFor(() => expect(isRefreshed()).toBe(true));
  expect(onChosen).not.toHaveBeenCalled();
});
