// The unit-scope readiness panel (R25) with the API replaced: what unit and division scope cover, the active people with no
// primary unit today, the roles holding a grant at unit or division scope (read only with admin.roles), and the link to
// the setting, which the panel never changes.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { CurrentUser } from '../../auth/session';
import type { AgencyRoles, AgencySettingsView, Personnel } from './api';

const mock = vi.hoisted(() => ({
  settings: vi.fn<() => Promise<AgencySettingsView>>(),
  personnel: vi.fn<() => Promise<Personnel[]>>(),
  roles: vi.fn<() => Promise<AgencyRoles>>(),
  permissions: [] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  agencySettingsViewQuery: { queryKey: ['admin', 'settings'], queryFn: () => mock.settings() },
  personnelQuery: { queryKey: ['admin', 'personnel'], queryFn: () => mock.personnel() },
  rolesQuery: { queryKey: ['admin', 'roles'], queryFn: () => mock.roles() },
}));

const { UnitScopeReadiness, organizationScope, rolesWithUnitGrants, unassigned } = await import('./UnitScopeReadiness');

const view = (effectiveValue: string | null): AgencySettingsView =>
  ({
    state: 'TX',
    unrecognisedKeys: [],
    areas: [
      {
        name: 'Agency and state',
        settings: [
          {
            key: 'OrganizationScope',
            title: 'What unit and division scope cover',
            defaultValue: 'AgencyWide',
            effectiveValue,
            allowedValues: [
              { code: 'AgencyWide', label: 'The whole agency' },
              { code: 'Units', label: "The user's units" },
            ],
          },
        ],
      },
    ],
  }) as unknown as AgencySettingsView;

const person = (userId: string, isActive: boolean, primaryUnitId: string | null): Personnel => ({
  userId,
  displayName: userId,
  email: null,
  isActive,
  roles: [],
  primaryUnitId,
  primaryUnitName: primaryUnitId,
  unitEndsOn: null,
  roleEndsOn: null,
});

const role = (name: string, displayName: string, scopes: string[]) =>
  ({ name, displayName, grants: scopes.map((scope, i) => ({ permission: `p${i}`, scope })) }) as unknown as AgencyRoles['roles'][number];

const roles: AgencyRoles = {
  scopes: [],
  roles: [role('Supervisor', 'Supervisor', ['agency', 'unit']), role('Officer', 'Officer', ['own']), role('Detective', 'Detective', ['division'])],
};

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <UnitScopeReadiness />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  mock.permissions = ['admin.org', 'config.read'];
  mock.settings.mockReset().mockResolvedValue(view(null));
  mock.personnel.mockReset().mockResolvedValue([
    person('unassigned', true, null),
    person('assigned', true, 'north'),
    person('gone', false, null),
  ]);
  mock.roles.mockReset().mockResolvedValue(roles);
});

describe('the readiness counts', () => {
  it('counts active people with no primary unit today, and the roles with a unit or division grant', () => {
    expect(unassigned([person('a', true, null), person('b', true, 'u'), person('c', false, null)]).map((p) => p.userId)).toEqual(['a']);
    expect(rolesWithUnitGrants(roles)).toEqual(['Supervisor', 'Detective']);
    expect(organizationScope(view(null))).toEqual({ value: 'AgencyWide', label: 'The whole agency' });
    expect(organizationScope(view('Units'))).toEqual({ value: 'Units', label: "The user's units" });
  });
});

describe('the unit-scope readiness panel', () => {
  it('says what a change to units would narrow, without the roles for a reader without admin.roles, and passes axe', async () => {
    const { container } = show();
    expect(await screen.findByText('The whole agency')).toBeInTheDocument();
    expect(
      await screen.findByText(
        "1 active person has no primary unit today, so the records they write have no owning unit. Once access follows units, their permissions at unit or division scope reach no unit's records: only their own, those they are assigned to and those with no owning unit.",
      ),
    ).toBeInTheDocument();
    expect(screen.queryByText(/Roles holding/)).toBeNull();
    expect(mock.roles).not.toHaveBeenCalled();
    expect(screen.queryByRole('link')).toBeNull();
    expect(screen.getByText(/changes it on the Agency Settings page/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('names the roles holding a unit or division grant to a holder of admin.roles, and links to the setting for admin.config', async () => {
    mock.permissions = ['admin.org', 'config.read', 'admin.roles', 'admin.config'];
    show();
    expect(await screen.findByText('Roles holding a permission at unit or division scope: Supervisor, Detective.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Agency Settings page' })).toHaveAttribute('href', '/admin/configurations');
  });

  it('says the setting narrows nothing yet when no role holds such a grant', async () => {
    mock.permissions = ['admin.org', 'config.read', 'admin.roles'];
    mock.roles.mockResolvedValue({ scopes: [], roles: [role('Officer', 'Officer', ['own', 'agency'])] });
    show();
    expect(
      await screen.findByText('No role holds a permission at unit or division scope, so the setting narrows nothing yet.'),
    ).toBeInTheDocument();
  });

  it('speaks of the present once access follows units, and says when everyone has a unit', async () => {
    mock.settings.mockResolvedValue(view('Units'));
    mock.personnel.mockResolvedValue([person('assigned', true, 'north'), person('gone', false, null)]);
    show();
    expect(await screen.findByText("The user's units")).toBeInTheDocument();
    expect(screen.getByText(/covers the records owned by the holder's units/)).toBeInTheDocument();
    expect(await screen.findByText('Every active person has a primary unit today.')).toBeInTheDocument();
  });

  it('counts several people in words', async () => {
    mock.settings.mockResolvedValue(view('Units'));
    mock.personnel.mockResolvedValue([person('a', true, null), person('b', true, null)]);
    show();
    expect(
      await screen.findByText(
        "2 active people have no primary unit today, so the records they write have no owning unit. Their permissions at unit or division scope reach no unit's records: only their own, those they are assigned to and those with no owning unit.",
      ),
    ).toBeInTheDocument();
  });
});
