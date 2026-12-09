// The warrant list's filter form with the router, the typed-search state and the API replaced: the form is remounted
// only when the filters change from outside it (frontend-conventions, "A filter form keeps its focus").
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { WarrantListParams } from './api';

const navigate = vi.fn();
const typedState = vi.hoisted(() => ({ q: undefined as string | undefined }));

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/warrants">{children}</a>,
  useNavigate: () => navigate,
  useMatch: () => undefined,
  useRouterState: () => undefined,
}));
vi.mock('../../components/typedSearch', async (original) => ({
  ...(await original<typeof import('../../components/typedSearch')>()),
  useTypedSearch: () => (typedState.q === undefined ? undefined : { q: typedState.q }),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', hotkeys: {} }, error: null }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['warrant.read'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  warrantListQuery: (params: WarrantListParams) => ({
    queryKey: ['warrants', 'list', params],
    queryFn: () => Promise.resolve({ items: [], pageNumber: 1, pageSize: 50, totalCount: 0 }),
  }),
  warrantOptionsQuery: () => ({
    queryKey: ['warrants', 'options'],
    queryFn: () => Promise.resolve({ warrantTypes: [] }),
  }),
}));

const { WarrantListScreen } = await import('./WarrantListScreen');

const base: WarrantListParams = {
  status: 'Active',
  sort: 'issued',
  desc: true,
  page: 1,
  size: 50,
} as WarrantListParams;
const box = () => screen.getByRole('searchbox', { name: /Warrant #/ });

function show(q?: string) {
  typedState.q = q;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const ui = () => (
    <QueryClientProvider client={client}>
      <WarrantListScreen params={base} />
    </QueryClientProvider>
  );
  const result = render(ui());
  return {
    show: (next?: string) => {
      typedState.q = next;
      result.rerender(ui());
    },
  };
}

beforeEach(() => {
  navigate.mockReset();
  typedState.q = undefined;
});

describe('WarrantListScreen filters', () => {
  it('keeps the focus in the form when its own search changes the entry', async () => {
    const view = show();
    const field = box();
    await userEvent.type(field, 'W-100{Enter}');
    expect(navigate).toHaveBeenCalled();
    view.show('W-100');
    expect(box()).toBe(field);
    expect(field).toHaveFocus();
  });

  it('shows the filters of an entry reached from outside the form (Back, a link)', () => {
    const view = show('W-100');
    view.show('W-200');
    expect(box()).toHaveValue('W-200');
  });

  it("shows the first entry's filters again after a search and Back to it", async () => {
    const view = show();
    await userEvent.type(box(), 'W-100{Enter}');
    view.show('W-100');
    view.show(undefined);
    expect(box()).toHaveValue('');
  });
});
