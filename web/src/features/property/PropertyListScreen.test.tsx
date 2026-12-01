// The property list's filter form with the router and the API replaced: the form is remounted only when the filters
// change from outside it (frontend-conventions, "A filter form keeps its focus").
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { PropertyListParams } from './api';

const navigate = vi.fn();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/property">{children}</a>,
  useNavigate: () => navigate,
  useMatch: () => undefined,
  useRouterState: () => undefined,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['property.read'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./SerialSearch', () => ({ SerialSearch: () => null }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  propertyListQuery: (params: PropertyListParams) => ({
    queryKey: ['property', 'list', params],
    queryFn: () => Promise.resolve({ items: [], pageNumber: 1, pageSize: 50, totalCount: 0 }),
  }),
}));

const { PropertyListScreen } = await import('./PropertyListScreen');

const base: PropertyListParams = { sort: 'recordNumber', desc: true, page: 1, size: 50 };
const box = () => screen.getByRole('textbox', { name: 'Make' });

function show(params: PropertyListParams) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const ui = (p: PropertyListParams) => (
    <QueryClientProvider client={client}>
      <PropertyListScreen params={p} />
    </QueryClientProvider>
  );
  const result = render(ui(params));
  return { show: (p: PropertyListParams) => result.rerender(ui(p)) };
}

beforeEach(() => navigate.mockReset());

describe('PropertyListScreen filters', () => {
  it('keeps the focus in the form when its own search changes the address', async () => {
    const view = show(base);
    const field = box();
    await userEvent.type(field, 'Dell{Enter}');
    expect(navigate).toHaveBeenCalled();
    view.show({ ...base, make: 'Dell' });
    expect(box()).toBe(field);
    expect(field).toHaveFocus();
  });

  it('shows the filters of an address reached from outside the form (Back, a link)', () => {
    const view = show({ ...base, make: 'Dell' });
    view.show({ ...base, make: 'Apple' });
    expect(box()).toHaveValue('Apple');
  });

  it("shows the first address's filters again after a search and Back to it", async () => {
    const view = show(base);
    await userEvent.type(box(), 'Dell{Enter}');
    view.show({ ...base, make: 'Dell' });
    view.show(base);
    expect(box()).toHaveValue('');
  });
});
