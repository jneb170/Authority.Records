// The validation worklist opens one warrant at a time: while one is being read, or its dialog is open, no other row's
// Validate can start, so an answer never replaces the warrant under an open dialog (which would record the validation
// against the wrong warrant).
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { Warrant, WarrantListItem } from './api';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['warrant.read', 'warrant.validate'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } }),
}));

const pending = new Map<string, (w: Warrant) => void>();
vi.mock('./api', async (original) => {
  const { aWarrant, options } = await import('./testWarrant');
  const row = (id: string, recordNumber: number): WarrantListItem => {
    const w = aWarrant({ id, recordNumber });
    return {
      id,
      recordNumber,
      warrantNumber: w.warrantNumber,
      typeId: w.typeId,
      typeLabel: w.typeLabel,
      status: 'Active',
      level: w.level,
      issuedOn: w.issuedOn,
      receivedOn: w.receivedOn,
      subjectNameId: 'n1',
      subjectDisplayName: 'ROE, RAY',
      subjectNameAsOnWarrant: 'Ray Roe',
      cautions: [],
      attention: ['validation-overdue'],
      validationDueOn: '2026-08-13',
      pastStatedExpiry: false,
      isSealed: false,
    };
  };
  return {
    ...(await original<typeof import('./api')>()),
    warrantListQuery: () => ({
      queryKey: ['warrants', 'list'],
      queryFn: () =>
        Promise.resolve({ items: [row('w1', 60001), row('w2', 60002)], totalCount: 2, pageNumber: 1, pageSize: 50 }),
    }),
    warrantOptionsQuery: () => ({ queryKey: ['warrants', 'options'], queryFn: () => Promise.resolve(options) }),
    warrantQuery: (id: string) => ({
      queryKey: ['warrants', 'detail', id],
      queryFn: () => new Promise<Warrant>((resolve) => pending.set(id, resolve)),
    }),
  };
});

const { ValidationWorklistScreen } = await import('./ValidationWorklistScreen');
const { aWarrant } = await import('./testWarrant');

it('lets no second Validate start while one warrant is opening or open', async () => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <ValidationWorklistScreen search={{}} />
    </QueryClientProvider>,
  );
  const u = userEvent.setup();
  const first = await screen.findByRole('button', { name: 'Validate warrant #60001' });
  const second = screen.getByRole('button', { name: 'Validate warrant #60002' });
  await vi.waitFor(() => expect(first).toBeEnabled());

  await u.click(first);
  // While the first warrant is being read, the other row cannot start a second read.
  expect(second).toBeDisabled();
  await u.click(second);
  expect([...pending.keys()]).toEqual(['w1']);

  pending.get('w1')?.(aWarrant({ id: 'w1', recordNumber: 60001 }));
  const dialog = await screen.findByRole('dialog', { name: 'Record a validation' });
  expect(dialog).toBeInTheDocument();
  // And while its dialog is open.
  expect(screen.getByRole('button', { name: 'Validate warrant #60002', hidden: true })).toBeDisabled();
});
