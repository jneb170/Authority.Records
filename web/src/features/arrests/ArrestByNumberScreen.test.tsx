// The arrest by its number (classic retirement B11): the classic page's address redirects here, writing its
// ?autoModify=true as ?modify=1, so the screen carries ?modify=1 to the arrest's own address and the arrest opens in
// Modify, as the page did. The router and the request are replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { vi } from 'vitest';

const navigate = vi.fn(() => Promise.resolve());
const asked: number[] = [];

vi.mock('@tanstack/react-router', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@tanstack/react-router')>()),
  useNavigate: () => navigate,
  Link: () => null,
}));
vi.mock('./api', async (importOriginal) => ({
  ...(await importOriginal<typeof import('./api')>()),
  arrestByNumberQuery: (recordNumber: number) => ({
    queryKey: ['arrest', 'by-number', recordNumber],
    queryFn: () => {
      asked.push(recordNumber);
      return { id: 'arrest-id', recordNumber };
    },
    retry: false,
  }),
}));

// The not-found page's hint reads the signed-in user: one of one agency, so it says nothing more.
vi.mock('../../auth/session', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: ['arrest.read'] }),
}));

const { ArrestByNumberScreen } = await import('./ArrestScreen');

const show = (ui: React.ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {ui}
    </QueryClientProvider>,
  );

beforeEach(() => {
  navigate.mockClear();
  asked.length = 0;
});

it('opens the arrest at its own address, replacing this one, and carries nothing else', async () => {
  show(<ArrestByNumberScreen recordNumber="10007" />);
  await waitFor(() =>
    expect(navigate).toHaveBeenCalledWith({
      to: '/arrests/$arrestId',
      params: { arrestId: 'arrest-id' },
      search: {},
      replace: true,
    }),
  );
  expect(asked).toEqual([10007]);
});

it('carries ?modify=1 on, so the arrest opens in Modify', async () => {
  show(<ArrestByNumberScreen recordNumber="10007" modify />);
  await waitFor(() =>
    expect(navigate).toHaveBeenCalledWith({
      to: '/arrests/$arrestId',
      params: { arrestId: 'arrest-id' },
      search: { modify: 1 },
      replace: true,
    }),
  );
});

it('asks nothing for a number that is not one', async () => {
  show(<ArrestByNumberScreen recordNumber="10007x" modify />);
  expect(await screen.findByRole('heading', { level: 1, name: 'Arrest not found' })).toBeInTheDocument();
  expect(asked).toEqual([]);
  expect(navigate).not.toHaveBeenCalled();
});
