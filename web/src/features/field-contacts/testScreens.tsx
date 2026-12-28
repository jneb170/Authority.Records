// The area's screens in a real router over their own routes, with the API and the signed-in user replaced: for the tests in
// which the address, the history or a step from one screen to the next is what is tested. Each test file mocks
// '../../api/client', '../../auth/session', '../../api/agency' and '../../routes/base' with the functions here.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRouter,
  Outlet,
  RouterProvider,
  type AnyRoute,
} from '@tanstack/react-router';
import { render } from '@testing-library/react';
import { ApiProblem } from '../../api/problems';
import type { FieldContactListItem, FieldContactOptions } from './api';
import { contactOptions } from './testData';

interface Init {
  params?: { path?: Record<string, string>; query?: Record<string, unknown> };
  body?: unknown;
}
export interface Sent {
  /** The method and the address below /api/v1, its ids filled in: "POST /field-contacts/c1/holds". */
  call: string;
  query?: Record<string, unknown>;
  body?: unknown;
}

const fresh = () => ({
  sent: [] as Sent[],
  permissions: [] as string[],
  options: contactOptions() as FieldContactOptions,
  /** Answers by call; an ApiProblem is thrown, a function is asked each time. What has none answers {}. */
  answers: {} as Record<string, unknown>,
});
export const server = fresh();
export const resetServer = () => Object.assign(server, fresh());

/** What was asked of the server besides the screens' own lists and settings. */
export const sentTo = (part: string) => server.sent.filter((s) => s.call.includes(part));

const call =
  (method: string) =>
  (url: string, init: Init = {}) => {
    const path = url
      .replace('/api/v1', '')
      .replace(/\{(\w+)\}/g, (_, name: string) => init.params?.path?.[name] ?? `{${name}}`);
    const sent: Sent = { call: `${method} ${path}` };
    if (init.params?.query) sent.query = init.params.query;
    if (init.body !== undefined) sent.body = init.body;
    server.sent.push(sent);
    if (path === '/field-contacts/options') return server.options;
    if (path === '/me/settings') return { settings: [] };
    const answer = server.answers[sent.call];
    const given: unknown = typeof answer === 'function' ? (answer as (s: Sent) => unknown)(sent) : answer;
    if (given instanceof ApiProblem) throw given;
    return given ?? {};
  };
export const fakeApi = { GET: call('GET'), POST: call('POST'), PUT: call('PUT'), DELETE: call('DELETE') };
export const fakeUnwrap = async (f: () => unknown) => await f();

export const fakeSession = {
  useCurrentUser: () => ({ userId: 'me', permissions: server.permissions }),
  hasPermission: (u: { permissions: string[] } | null | undefined, p: string) => u?.permissions.includes(p) ?? false,
};
export const fakeAgency = {
  useAgencySettings: () => ({
    data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', hotkeys: {} },
    error: null,
  }),
};

export const testRoot = createRootRoute({ component: Outlet, notFoundComponent: () => <h1>Page not found</h1> });

/** Opens the area at an address, as the signed-in user with `server.permissions`. */
export async function openScreens(address: string) {
  const { fieldContactRoutes } = await import('./routes');
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createRouter({
    routeTree: testRoot.addChildren([...fieldContactRoutes] as never) as unknown as AnyRoute,
    history: createMemoryHistory({ initialEntries: [address] }),
    context: { user: fakeSession.useCurrentUser(), queryClient: client } as never,
    defaultNotFoundComponent: () => <h1>Page not found</h1>,
  });
  const view = render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router as never} />
    </QueryClientProvider>,
  );
  return { router, client, ...view };
}

/** One part alone, outside the router's routes but with its links working. */
export function openPart(part: ReactNode) {
  const root = createRootRoute({ component: () => <>{part}</> });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router as never} />
    </QueryClientProvider>,
  );
}

export const listItem = (n: number, change: Partial<FieldContactListItem> = {}): FieldContactListItem =>
  ({
    id: `c${n}`,
    recordNumber: n,
    kind: 'Consensual',
    status: 'Submitted',
    awaitsReview: false,
    isReviewed: false,
    isDeleted: false,
    contactedAt: '2026-11-20T20:05:00',
    submittedAtUtc: '2026-11-20T21:00:00',
    reason: 'Suspicious person',
    place: '1 Main St',
    officer: 'Chen, M',
    person: { name: 'Doe, Jo', nameWithheld: false, pseudonym: null, role: 'Contacted' },
    ...change,
  }) as unknown as FieldContactListItem;

export const pageOf = <T,>(items: T[], total = items.length, page = 1, size = 50) => ({
  items,
  pageNumber: page,
  pageSize: size,
  totalCount: total,
  totalPages: Math.ceil(total / size),
  firstItemNumber: total === 0 ? 0 : (page - 1) * size + 1,
  lastItemNumber: Math.min(page * size, total),
});

export const refusal = (status: number, code: string, detail: string, errors?: Record<string, string[]>) =>
  new ApiProblem(status, { status, code, detail, ...(errors && { errors }) });
