import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import { vi } from 'vitest';
import { incomingKeys } from '../api/incoming';

let pathname = '/';
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useRouterState: () => pathname,
}));
const read = vi.fn();
vi.mock('../api/incoming', async (original) => {
  const real = await original<typeof import('../api/incoming')>();
  return {
    ...real,
    incomingCountsQuery: { ...real.incomingCountsQuery, queryFn: () => Promise.resolve(read() as unknown) },
  };
});
const { IncomingCount } = await import('./IncomingCount');

const mount = () => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const ui = () => (
    <QueryClientProvider client={client}>
      <a href="/app/incoming">
        <IncomingCount />
      </a>
    </QueryClientProvider>
  );
  return { client, ui, ...render(ui()) };
};

beforeEach(() => {
  pathname = '/';
  vi.clearAllMocks();
});

it('says how many wait, and that some waited too long, in words', async () => {
  read.mockReturnValue({ open: 1204, overdue: 2, withheld: 5 });
  mount();
  expect(await screen.findByText('999+')).toHaveAttribute('aria-hidden', 'true');
  expect(screen.getByRole('link', { name: '1,204 waiting, 2 too long' })).toBeInTheDocument();
});

it('shows nothing when none waits', async () => {
  read.mockReturnValue({ open: 0, overdue: 0, withheld: 5 });
  const { client } = mount();
  await waitFor(() => expect(client.getQueryData(incomingKeys.counts)).toBeDefined());
  // The render that follows what was read.
  await act(() => Promise.resolve());
  expect(screen.getByRole('link')).toBeEmptyDOMElement();
});

it('is read again on another page once it is a minute old, not before', async () => {
  read.mockReturnValue({ open: 1, overdue: 0, withheld: 0 });
  const { client, ui, rerender } = mount();
  await screen.findByText('1');
  pathname = '/names';
  rerender(ui());
  await act(() => Promise.resolve());
  expect(read).toHaveBeenCalledTimes(1);
  read.mockReturnValue({ open: 3, overdue: 0, withheld: 0 });
  client.setQueryData(incomingKeys.counts, { open: 1, overdue: 0, withheld: 0 }, { updatedAt: Date.now() - 61_000 });
  pathname = '/vehicles';
  rerender(ui());
  expect(await screen.findByText('3')).toBeInTheDocument();
  expect(read).toHaveBeenCalledTimes(2);
});
