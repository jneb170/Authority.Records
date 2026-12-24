// The new-role screen (roadmap 1.3R PR 6, R1 and R3) mounted with the API replaced: what it sends for an empty role and for a
// copy, the copy without what the editor doesn't hold, the confirmation of restricted access, and refusals on their fields.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { AgencyRole, PermissionEntry, RolePreview } from './api';
import { entry, preview, role } from './roleTestData';

const mock = vi.hoisted(() => ({
  roles: [] as AgencyRole[],
  catalog: [] as PermissionEntry[],
  preview: vi.fn<(...args: unknown[]) => Promise<RolePreview>>(),
  create: vi.fn(),
  navigate: vi.fn(() => Promise.resolve()),
  shouldBlock: (): boolean => false,
}));

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/admin/roles">{children}</a>,
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: () => boolean }) => {
    mock.shouldBlock = shouldBlockFn;
    return { status: 'idle' };
  },
  useNavigate: () => mock.navigate,
  useRouterState: () => undefined,
}));
vi.mock('../../layout/NotFoundScreen', () => ({ NotFoundScreen: () => <h1>Page not found</h1> }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  allRolesQuery: { queryKey: ['admin', 'roles', 'all'], queryFn: () => ({ roles: mock.roles }) },
  permissionCatalogQuery: { queryKey: ['admin', 'permissions'], queryFn: () => mock.catalog },
  rolePreviewQuery: (...args: unknown[]) => ({ queryKey: ['preview', ...args], queryFn: () => mock.preview(...args) }),
  createRole: (...args: unknown[]) => mock.create(...args) as unknown,
}));

const { RoleNewScreen } = await import('./RoleNewScreen');

const show = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RoleNewScreen />
    </QueryClientProvider>,
  );
const startWith = async (u: ReturnType<typeof userEvent.setup>, option: string) => {
  await u.click(screen.getByRole('button', { name: /Starts with/ }));
  await u.click(await screen.findByRole('option', { name: option }));
};

beforeEach(() => {
  mock.roles = [
    role('Officer', { version: 7, grants: { 'incident.read': 'agency', 'incident.write': 'unit', 'case.read': 'agency' } }),
    role('Analyst', { isRetired: true }),
  ];
  mock.catalog = [
    entry('incident.read'),
    entry('incident.write', { requires: ['incident.read'], scopes: ['own', 'unit', 'agency'] }),
    entry('case.read', { scopes: ['assigned', 'agency'] }),
  ];
  mock.preview.mockReset().mockResolvedValue(preview());
  mock.create.mockReset().mockResolvedValue({ role: 'custom-aaaaaaaaaaaa', version: 1 });
  mock.navigate.mockClear();
});

describe('the new-role screen', () => {
  it('asks for a name and what the role starts with before it sends anything, and passes axe', async () => {
    const u = userEvent.setup();
    const { container } = show();
    await u.click(await screen.findByRole('button', { name: 'Make the role' }));
    expect(screen.getByText('Enter a name.')).toBeInTheDocument();
    expect(screen.getByText('Choose what the role starts with.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('textbox', { name: /Name/ })).toHaveFocus());
    expect(mock.create).not.toHaveBeenCalled();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('makes a role with nothing, and opens it', async () => {
    const u = userEvent.setup();
    show();
    await u.type(await screen.findByRole('textbox', { name: /Name/ }), ' Front desk ');
    await startWith(u, 'Nothing');
    expect(mock.shouldBlock()).toBe(true);
    await u.click(screen.getByRole('button', { name: 'Make the role' }));
    await waitFor(() => expect(mock.navigate).toHaveBeenCalled());
    expect(mock.preview).not.toHaveBeenCalled();
    expect(mock.create).toHaveBeenCalledWith({
      name: 'Front desk',
      description: null,
      copyFrom: null,
      grants: null,
      confirmRestrictedAccess: false,
    });
    expect(mock.navigate).toHaveBeenCalledWith({
      to: '/admin/roles/$role',
      params: { role: 'custom-aaaaaaaaaaaa' },
      state: { roleNotice: 'Front desk is made. Nobody holds it, and it cannot be given to people yet: that comes with a later update.' },
    });
    // Leaving for the role it made asks nothing.
    expect(mock.shouldBlock()).toBe(false);
  });

  it('copies a role whole, as the screen showed it, and offers no retired one', async () => {
    const u = userEvent.setup();
    show();
    await u.type(await screen.findByRole('textbox', { name: /Name/ }), 'Reserve officer');
    await u.click(screen.getByRole('button', { name: /Starts with/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual(['Nothing', 'What Officer grants']);
    await u.click(screen.getByRole('option', { name: 'What Officer grants' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Make the role' })).toBeEnabled());
    // Asked for no role yet: everything the editor could not give is named, not only what a role would gain.
    expect(mock.preview).toHaveBeenCalledWith(null, 7, mock.roles[0]?.grants);
    await u.click(screen.getByRole('button', { name: 'Make the role' }));
    await waitFor(() =>
      expect(mock.create).toHaveBeenCalledWith(
        expect.objectContaining({
          copyFrom: 'Officer',
          grants: [
            { permission: 'case.read', scope: 'agency' },
            { permission: 'incident.read', scope: 'agency' },
            { permission: 'incident.write', scope: 'unit' },
          ],
        }),
      ),
    );
  });

  it('never makes an empty role of a copy whose role was retired meanwhile', async () => {
    mock.create.mockRejectedValueOnce(
      new ApiProblem(422, { status: 422, code: 'role-retired', detail: 'Officer is retired.' }),
    );
    const u = userEvent.setup();
    show();
    await u.type(await screen.findByRole('textbox', { name: /Name/ }), 'Front desk');
    await startWith(u, 'What Officer grants');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Make the role' })).toBeEnabled());
    mock.roles = mock.roles.map((r) => ({ ...r, isRetired: true }));
    await u.click(screen.getByRole('button', { name: 'Make the role' }));
    expect(await screen.findByText('That role is not in use any more. Choose again.')).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Make the role' }));
    expect(mock.create).toHaveBeenCalledTimes(1);
    expect(mock.navigate).not.toHaveBeenCalled();
  });

  it('says what a copy leaves out, and makes it without them', async () => {
    mock.preview.mockResolvedValue(
      preview({
        cannotGrant: [
          { permission: 'incident.write', scope: 'unit', youHold: null },
          { permission: 'case.read', scope: 'agency', youHold: 'assigned' },
        ],
      }),
    );
    const u = userEvent.setup();
    show();
    await u.type(await screen.findByRole('textbox', { name: /Name/ }), 'Reserve officer');
    await startWith(u, 'What Officer grants');
    const said = (await screen.findByText('The copy leaves something out')).closest('[role="status"]') as HTMLElement;
    expect(within(said).getAllByRole('listitem').map((li) => li.textContent)).toEqual([
      'Do incident.write',
      'Do case.read (records assigned to them)',
    ]);
    await u.click(screen.getByRole('button', { name: 'Make the role without them' }));
    await waitFor(() =>
      expect(mock.create).toHaveBeenCalledWith(
        expect.objectContaining({
          copyFrom: 'Officer',
          grants: [
            { permission: 'case.read', scope: 'assigned' },
            { permission: 'incident.read', scope: 'agency' },
          ],
        }),
      ),
    );
  });

  it('leaves out what the role copied alone can hold, though the editor holds it too', async () => {
    mock.catalog = mock.catalog.map((e) => (e.permission === 'case.read' ? { ...e, heldOnlyBy: 'Officer' } : e));
    const u = userEvent.setup();
    show();
    await u.type(await screen.findByRole('textbox', { name: /Name/ }), 'Reserve officer');
    await startWith(u, 'What Officer grants');
    const said = (await screen.findByText('The copy leaves something out')).closest('[role="status"]') as HTMLElement;
    expect(within(said).getAllByRole('listitem').map((li) => li.textContent)).toEqual(['Do case.read']);
    await u.click(screen.getByRole('button', { name: 'Make the role without them' }));
    await waitFor(() => expect(mock.create).toHaveBeenCalled());
    const sent = mock.create.mock.calls[0]?.[0] as { grants: { permission: string }[] };
    expect(sent.grants.map((g) => g.permission)).not.toContain('case.read');
  });

  it('asks before a copy that gives restricted access, and makes nothing when it is called off', async () => {
    mock.create.mockRejectedValueOnce(
      new ApiProblem(422, {
        status: 422,
        code: 'confirmation-required',
        opens: [{ permission: 'case.read', area: 'Cases', description: 'See cases' }],
      }),
    );
    const u = userEvent.setup();
    show();
    await u.type(await screen.findByRole('textbox', { name: /Name/ }), 'Reserve officer');
    await startWith(u, 'What Officer grants');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Make the role' })).toBeEnabled());
    await u.click(screen.getByRole('button', { name: 'Make the role' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    await u.click(within(ask).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(mock.create).toHaveBeenCalledTimes(1);
    expect(mock.navigate).not.toHaveBeenCalled();
    expect(mock.shouldBlock()).toBe(true);
  });

  it('shows the form’s refusal on its field, and any other as the server words it', async () => {
    mock.create
      .mockRejectedValueOnce(
        new ApiProblem(400, { status: 400, code: 'validation', errors: { Name: ['A name holds no double quote.'] } }),
      )
      .mockRejectedValueOnce(
        new ApiProblem(422, { status: 422, code: 'refused', detail: 'Another role is already called Front desk.' }),
      );
    const u = userEvent.setup();
    show();
    await u.type(await screen.findByRole('textbox', { name: /Name/ }), 'Front "desk"');
    await startWith(u, 'Nothing');
    await u.click(screen.getByRole('button', { name: 'Make the role' }));
    expect(await screen.findByText('A name holds no double quote.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('textbox', { name: /Name/ })).toHaveFocus());
    await u.click(screen.getByRole('button', { name: 'Make the role' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Another role is already called Front desk.');
    expect(mock.navigate).not.toHaveBeenCalled();
  });
});
