// The incident by its number (classic retirement B4): the classic page's address redirects here, writing its
// ?autoModify=true as ?edit=1, so the screen carries ?edit=1 to the incident's own address and the editor opens editing,
// as the page opened in Modify. The router and the request are replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { vi } from 'vitest';

const navigate = vi.fn(() => Promise.resolve());
const asked: number[] = [];

vi.mock('@tanstack/react-router', () => ({ useNavigate: () => navigate, Link: () => null }));
vi.mock('./api', () => ({
  incidentByNumberQuery: (recordNumber: number) => ({
    queryKey: ['incident', 'by-number', recordNumber],
    queryFn: () => {
      asked.push(recordNumber);
      return { id: 'incident-id', recordNumber };
    },
    retry: false,
  }),
}));

const { IncidentByNumberScreen } = await import('./IncidentByNumberScreen');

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

it('opens the incident at its own address, replacing this one, and carries nothing else', async () => {
  show(<IncidentByNumberScreen recordNumber="10000" />);
  await waitFor(() =>
    expect(navigate).toHaveBeenCalledWith({
      to: '/incidents/$incidentId',
      params: { incidentId: 'incident-id' },
      search: {},
      replace: true,
    }),
  );
  expect(asked).toEqual([10000]);
});

it('carries ?edit=1 on, so the editor opens editing', async () => {
  show(<IncidentByNumberScreen recordNumber="10000" edit />);
  await waitFor(() =>
    expect(navigate).toHaveBeenCalledWith({
      to: '/incidents/$incidentId',
      params: { incidentId: 'incident-id' },
      search: { edit: true },
      replace: true,
    }),
  );
});

it('asks nothing for a number that is not one', async () => {
  show(<IncidentByNumberScreen recordNumber="10000x" edit />);
  expect(await screen.findByRole('heading', { level: 1, name: 'Page not found' })).toBeInTheDocument();
  expect(asked).toEqual([]);
  expect(navigate).not.toHaveBeenCalled();
});
