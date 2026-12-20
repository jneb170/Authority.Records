// The classify screen and the profile's organization card (roadmap 1.13 PR 5a), mounted with the router, the session and
// the API replaced: what they send and show from what the server answers.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { Name } from '../api';

let permissions = ['name.read', 'name.write'];
let listItems: unknown[] = [];
const acquire = vi.fn();
const release = vi.fn();
const saveOrganizationDetails = vi.fn();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/names">{children}</a>,
}));
vi.mock('../../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../api', async (original) => ({
  ...(await original<typeof import('../api')>()),
  nameListQuery: (params: unknown) => ({
    queryKey: ['names', 'list', params],
    queryFn: () => Promise.resolve({ items: listItems, pageNumber: 1, pageSize: 50, totalCount: listItems.length }),
  }),
  organizationTypesQuery: {
    queryKey: ['organization-types'],
    queryFn: () =>
      Promise.resolve([
        { code: 'Business', label: 'Business' },
        { code: 'FinancialInstitution', label: 'Financial institution' },
        { code: 'Religious', label: 'Religious organization' },
      ]),
  },
  nameLockRoutes: () => ({
    state: () => Promise.resolve({ isLocked: false, lockedBy: null }),
    acquire,
    release,
    renew: vi.fn(),
    releaseUrl: '',
  }),
  saveOrganizationDetails: (...args: unknown[]) => saveOrganizationDetails(...args) as unknown,
}));

const { ClassifyOrganizationsScreen } = await import('./ClassifyOrganizationsScreen');
const { OrganizationPanel, checkOrganizationDetails } = await import('./OrganizationPanel');

const wrap = (ui: ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {ui}
    </QueryClientProvider>,
  );

const org = (over: object) => ({
  id: 'o1',
  version: 'v1',
  recordNumber: 10100,
  nameType: 'Business',
  lastOrBusinessName: 'Lone Star Credit Union',
  organizationType: null,
  suggestedOrganizationType: 'FinancialInstitution',
  closedOn: null,
  isLocked: false,
  lockedByUserId: null,
  ...over,
});

beforeEach(() => {
  permissions = ['name.read', 'name.write'];
  acquire.mockReset().mockResolvedValue(undefined);
  release.mockReset().mockResolvedValue(undefined);
  saveOrganizationDetails.mockReset().mockResolvedValue(undefined);
  listItems = [];
});

describe('Classify organizations (D20)', () => {
  it('starts each organization at its suggestion, saves the selected ones one by one, and reports a skipped one', async () => {
    listItems = [
      org({}),
      org({
        id: 'o2',
        version: 'v2',
        recordNumber: 10101,
        lastOrBusinessName: 'Grace Chapel',
        suggestedOrganizationType: 'Religious',
      }),
      org({ id: 'o3', recordNumber: 10102, lastOrBusinessName: 'Acme', suggestedOrganizationType: null }),
    ];
    acquire
      .mockResolvedValueOnce(undefined)
      .mockRejectedValueOnce(
        new ApiProblem(409, { code: 'record.locked', lockedBy: { userId: 'u', displayName: 'D. Reyes' } }),
      );
    const u = userEvent.setup();
    const { container } = wrap(<ClassifyOrganizationsScreen page={1} size={50} onPage={vi.fn()} />);
    const list = await screen.findByRole('list', { name: 'Organizations to classify' });
    await waitFor(() =>
      expect(within(list).getByRole('button', { name: /Type of Lone Star Credit Union/ })).toHaveTextContent(
        'Financial institution',
      ),
    );
    // No suggestion, no choice: its Save waits for one.
    expect(screen.getByRole('button', { name: 'Save the type of Acme' })).toBeDisabled();
    expect((await axe(container)).violations).toEqual([]);

    await u.click(screen.getByRole('checkbox', { name: 'Select Lone Star Credit Union' }));
    await u.click(screen.getByRole('checkbox', { name: 'Select Grace Chapel' }));
    await u.click(screen.getByRole('button', { name: 'Save selected (2)' }));

    expect(await screen.findByText('1 organization classified.')).toBeInTheDocument();
    expect(screen.getByText(/Grace Chapel \(No\. 10101\): skipped: D\. Reyes is editing it/)).toBeInTheDocument();
    expect(saveOrganizationDetails).toHaveBeenCalledTimes(1);
    expect(saveOrganizationDetails.mock.calls[0]?.[1]).toMatchObject({
      organizationType: 'FinancialInstitution',
      expectedVersion: 'v1',
    });
  });

  it('lets a reader see the list but save nothing', async () => {
    permissions = ['name.read'];
    listItems = [org({})];
    wrap(<ClassifyOrganizationsScreen page={1} size={50} onPage={vi.fn()} />);
    expect(await screen.findByText('You can see these organizations but not record their type.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Save/ })).toBeNull();
  });
});

describe('the organization card on the profile (D2, D5)', () => {
  const settings = { organizationRequiredFields: ['Type'] } as never;
  const name = org({ organizationType: 'Business', closedOn: null }) as unknown as Name;
  const panel = (over: Partial<Parameters<typeof OrganizationPanel>[0]> = {}) =>
    wrap(
      <OrganizationPanel
        name={name}
        editing
        canWrite
        settings={settings}
        today="2026-12-20"
        expectedVersion="v-edit"
        onSaved={vi.fn()}
        onActivity={vi.fn()}
        {...over}
      />,
    );

  it('shows a type not recorded with the suggestion, and offers no change without the lock', async () => {
    panel({ name: org({}) as unknown as Name, editing: false });
    expect(await screen.findByText('Suggested from its name: Financial institution')).toBeInTheDocument();
    expect(screen.getByText('Not recorded', { exact: false })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Change type/ })).toBeNull();
  });

  it('saves the type and closed date at the edit’s version, under the lock', async () => {
    const onSaved = vi.fn();
    const saved = { ...name, closedOn: '2025-08-31', version: 'v2' };
    saveOrganizationDetails.mockResolvedValue(saved);
    const u = userEvent.setup();
    panel({ onSaved });
    await u.click(screen.getByRole('button', { name: 'Change type or closed date' }));
    const dialog = await screen.findByRole('dialog', { name: 'Organization type and closed date' });
    await u.type(within(dialog).getByLabelText(/Closed on/), '2025-08-31');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith(saved));
    expect(saveOrganizationDetails).toHaveBeenCalledWith('o1', {
      organizationType: 'Business',
      closedOn: '2025-08-31',
      checkOrganizationFields: true,
      expectedVersion: 'v-edit',
    });
    expect(await screen.findByText('Type and closed date saved.')).toBeInTheDocument();
  });

  it('checks what the server checks before sending', () => {
    expect(
      checkOrganizationDetails(
        { organizationType: '', closedOn: '' },
        { organizationType: 'Business' },
        '2026-12-20',
        true,
      ),
    ).toEqual({ organizationType: 'This agency requires an organization’s type.' });
    // A type never recorded may stay so: a save refuses only clearing a required type.
    expect(
      checkOrganizationDetails({ organizationType: '', closedOn: '' }, { organizationType: null }, '2026-12-20', true),
    ).toEqual({});
    expect(
      checkOrganizationDetails(
        { organizationType: 'Business', closedOn: '2026-12-21' },
        { organizationType: null },
        '2026-12-20',
        false,
      ).closedOn,
    ).toMatch(/has not come yet/);
  });

  it('puts the server’s field error on its field', async () => {
    saveOrganizationDetails.mockRejectedValue(
      new ApiProblem(400, {
        code: 'validation',
        errors: { ClosedOn: ['An organization cannot have closed on a date that has not come yet.'] },
      }),
    );
    const u = userEvent.setup();
    panel();
    await u.click(screen.getByRole('button', { name: 'Change type or closed date' }));
    const dialog = await screen.findByRole('dialog');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByLabelText(/Closed on/)).toHaveAccessibleDescription(/has not come yet/);
  });
});
