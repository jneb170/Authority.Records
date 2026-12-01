// A failed read again of the agency's settings or the form's lists keeps the new-order form and what was typed in it;
// only a first load shows the error (as the warrant page does).
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { ProtectionOrderOptions } from './api';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
  useRouterState: () => undefined,
  useNavigate: () => vi.fn(),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['protection-order.write', 'name.read'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

const settings = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' };
const options: ProtectionOrderOptions = {
  types: [],
  conditions: [],
  relationships: [],
  serviceMethods: [],
  expiringSoonDays: 30,
};
let failing = false;
vi.mock('../../api/agency', async () => {
  const { useQuery } = await import('@tanstack/react-query');
  return {
    useAgencySettings: () =>
      useQuery({
        queryKey: ['agency', 'settings'],
        queryFn: () => (failing ? Promise.reject(new ApiProblem(500, { code: 'x', title: 'Server error' })) : settings),
      }),
  };
});
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  protectionOrderOptionsQuery: () => ({
    queryKey: ['protection-orders', 'options'],
    queryFn: () => Promise.resolve(options),
  }),
}));

const { ProtectionOrderCreateScreen } = await import('./ProtectionOrderCreateScreen');

describe('the new-order form', () => {
  it('stays, with what was typed, when a read of the settings again fails', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const view = render(
      <QueryClientProvider client={client}>
        <ProtectionOrderCreateScreen />
      </QueryClientProvider>,
    );
    const field = await screen.findByLabelText(/Court case #/);
    await userEvent.type(field, '2026-CR-77');
    failing = true;
    await client.refetchQueries({ queryKey: ['agency', 'settings'] });
    view.rerender(
      <QueryClientProvider client={client}>
        <ProtectionOrderCreateScreen />
      </QueryClientProvider>,
    );
    expect(screen.queryByText(/Could not load your agency's settings/)).toBeNull();
    expect(screen.getByLabelText(/Court case #/)).toHaveValue('2026-CR-77');
  });
});
