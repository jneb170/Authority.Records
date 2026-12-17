// The name and location by-number screens (classic retirement B3) read the record by its number and replace their
// address with the record's own; a number that is not one asks nothing, and one not there says so. The router, the
// session and the requests are replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';

const navigate = vi.fn(() => Promise.resolve());
const asked: string[] = [];
let missing = false;

vi.mock('@tanstack/react-router', () => ({ useNavigate: () => navigate, Link: () => null }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  sessionQuery: { queryKey: ['session'], queryFn: () => ({ userId: 'me', permissions: [] }) },
}));
const byNumber = (kind: string) => (recordNumber: number) => ({
  queryKey: [kind, 'by-number', recordNumber],
  queryFn: () => {
    asked.push(`${kind} ${recordNumber}`);
    if (missing)
      throw new ApiProblem(404, { status: 404, title: 'Not found', code: 'not-found', detail: `No such ${kind}.` });
    return { id: `${kind}-id`, recordNumber };
  },
  retry: false,
});
vi.mock('../names/api', () => ({ nameByNumberQuery: byNumber('name') }));
vi.mock('../locations/api', () => ({ locationByNumberQuery: byNumber('location') }));

const { NameByNumberScreen } = await import('../names/NameByNumberScreen');
const { LocationByNumberScreen } = await import('../locations/LocationByNumberScreen');

const show = (ui: React.ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {ui}
    </QueryClientProvider>,
  );

beforeEach(() => {
  navigate.mockClear();
  asked.length = 0;
  missing = false;
});

it('opens a name by its number at its own address, replacing this one', async () => {
  show(<NameByNumberScreen recordNumber="10000" />);
  await waitFor(() =>
    expect(navigate).toHaveBeenCalledWith({ to: '/names/$nameId', params: { nameId: 'name-id' }, replace: true }),
  );
  expect(asked).toEqual(['name 10000']);
});

it('opens a location by its number at its own address, replacing this one', async () => {
  show(<LocationByNumberScreen recordNumber="20000" />);
  await waitFor(() =>
    expect(navigate).toHaveBeenCalledWith({
      to: '/locations/$locationId',
      params: { locationId: 'location-id' },
      replace: true,
    }),
  );
});

it('says a location not there is not found', async () => {
  missing = true;
  show(<LocationByNumberScreen recordNumber="99999" />);
  expect(await screen.findByText('No such location.')).toBeInTheDocument();
  expect(navigate).not.toHaveBeenCalled();
});

it('asks nothing for a number that is not one', async () => {
  show(<NameByNumberScreen recordNumber="1e5" />);
  expect(await screen.findByRole('heading', { level: 1, name: 'Page not found' })).toBeInTheDocument();
  expect(asked).toEqual([]);
});
