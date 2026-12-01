// The protection order list's filter form with the router and the API replaced: the form is remounted only when the
// filters change from outside it (frontend-conventions, "A filter form keeps its focus").
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { ProtectionOrderListParams } from './api';

const navigate = vi.fn();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/protection-orders">{children}</a>,
  useNavigate: () => navigate,
  useMatch: () => undefined,
  useRouterState: () => undefined,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['protectionorder.read'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  protectionOrderListQuery: (params: ProtectionOrderListParams) => ({
    queryKey: ['protection-orders', 'list', params],
    queryFn: () => Promise.resolve({ items: [], pageNumber: 1, pageSize: 50, totalCount: 0 }),
  }),
}));

const { ProtectionOrderListScreen } = await import('./ProtectionOrderListScreen');

const base: ProtectionOrderListParams = { sort: 'recordNumber', desc: true, page: 1, size: 50 };
const box = () => screen.getByRole('searchbox', { name: /Record # or court case #/ });

function show(params: ProtectionOrderListParams) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const ui = (p: ProtectionOrderListParams) => (
    <QueryClientProvider client={client}>
      <ProtectionOrderListScreen params={p} />
    </QueryClientProvider>
  );
  const result = render(ui(params));
  return { show: (p: ProtectionOrderListParams) => result.rerender(ui(p)) };
}

beforeEach(() => navigate.mockReset());

describe('ProtectionOrderListScreen filters', () => {
  it('keeps the focus in the form when its own search changes the address', async () => {
    const view = show(base);
    const field = box();
    await userEvent.type(field, '26-0001{Enter}');
    expect(navigate).toHaveBeenCalled();
    view.show({ ...base, q: '26-0001' });
    expect(box()).toBe(field);
    expect(field).toHaveFocus();
  });

  it('shows the filters of an address reached from outside the form (Back, a link)', () => {
    const view = show({ ...base, q: '26-0001' });
    view.show({ ...base, q: '26-0002' });
    expect(box()).toHaveValue('26-0002');
  });

  it("shows the first address's filters again after a search and Back to it", async () => {
    const view = show(base);
    await userEvent.type(box(), '26-0001{Enter}');
    view.show({ ...base, q: '26-0001' });
    view.show(base);
    expect(box()).toHaveValue('');
  });
});
