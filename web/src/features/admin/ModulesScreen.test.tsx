// The modules screen mounted with the API replaced: each module's state, what it needs and what needs it, who uses it;
// switching off after asking (naming the modules that stop with it), switching on, limiting to units, "hidden from
// everyone" for a limit with no unit, lifting a limit; each change sent with the version the list returned, the session
// read again after it, and refusals shown as the server words them.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { AgencyModule, OrgUnit } from './api';

const mock = vi.hoisted(() => ({
  modules: vi.fn<() => Promise<AgencyModule[]>>(),
  units: vi.fn<() => Promise<OrgUnit[]>>(),
  set: vi.fn(),
  limit: vi.fn(),
  permissions: [] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  modulesQuery: { queryKey: ['admin', 'modules'], queryFn: () => mock.modules() },
  unitsQuery: { queryKey: ['admin', 'units'], queryFn: () => mock.units() },
  setModule: (...args: unknown[]) => mock.set(...args) as unknown,
  setModuleUnits: (...args: unknown[]) => mock.limit(...args) as unknown,
}));

const { ModulesScreen, accessLines, dependantsOf, dependenciesOf, moduleState } = await import('./ModulesScreen');

const module = (key: string, name: string, over: Partial<AgencyModule> = {}): AgencyModule => ({
  key,
  name,
  description: `${name} records.`,
  switchable: true,
  dependsOn: [],
  permissions: [`${key}.read`],
  isSwitchedOn: true,
  isEnabled: true,
  version: 3,
  limitedToUnitIds: null,
  ...over,
});

const unit = (id: string, name: string, parentId: string | null, over: Partial<OrgUnit> = {}): OrgUnit => ({
  id,
  parentId,
  name,
  code: null,
  kind: 0,
  typeLabel: null,
  isActive: true,
  depth: parentId ? 1 : 0,
  version: 1,
  defaultRestriction: null,
  ...over,
});

const units = [
  unit('inv', 'Investigations', null, { kind: 1 }),
  unit('burglary', 'Burglary', 'inv'),
  unit('old', 'Old unit', null, { isActive: false }),
  unit('patrol', 'Patrol', null),
];

const modules = [
  module('cases', 'Cases', { dependsOn: ['incidents'] }),
  module('audit', 'Audit', { switchable: false }),
  module('incidents', 'Incidents'),
  // Switched off once: a module never changed is on, at version 0.
  module('warrants', 'Warrants', { isSwitchedOn: false, isEnabled: false, version: 2 }),
  module('reports', 'Reports and statistics', { limitedToUnitIds: ['burglary', 'patrol'] }),
  module('release', 'Records release', { limitedToUnitIds: [] }),
];

let client: QueryClient;

function show() {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ModulesScreen />
    </QueryClientProvider>,
  );
}

const card = (name: string) =>
  within(screen.getByRole('list', { name: 'Modules' }))
    .getAllByRole('listitem')
    .find((li) => within(li).queryByRole('heading', { name })) as HTMLElement;

beforeEach(() => {
  mock.permissions = ['admin.roles', 'config.read'];
  mock.modules.mockReset().mockResolvedValue(modules);
  mock.units.mockReset().mockResolvedValue(units);
  mock.set.mockReset().mockResolvedValue({ key: 'x', version: 4 });
  mock.limit.mockReset().mockResolvedValue({ key: 'x', version: 4 });
});

describe('the modules screen', () => {
  it('lists the switchable modules by name, then the core ones, each with its state, needs and users, and passes axe', async () => {
    const { container } = show();
    const list = await screen.findByRole('list', { name: 'Modules' });
    expect(
      within(list)
        .getAllByRole('heading')
        .map((h) => h.textContent),
    ).toEqual(['Cases', 'Incidents', 'Records release', 'Reports and statistics', 'Warrants', 'Audit']);
    expect(card('Cases')).toHaveTextContent('Needs' + 'Incidents');
    expect(card('Incidents')).toHaveTextContent('Needed by' + 'Cases');
    expect(card('Warrants')).toHaveTextContent('Off');
    expect(card('Audit')).toHaveTextContent('Always on');
    expect(card('Audit')).toHaveTextContent('A core module: it cannot be switched off or limited to units.');
    expect(within(card('Audit')).queryByRole('button')).toBeNull();
    await waitFor(() =>
      expect(card('Reports and statistics')).toHaveTextContent(
        'Only members of Investigations › Burglary and Patrol, and of the units beneath them',
      ),
    );
    expect(card('Records release')).toHaveTextContent('Hidden from everyone (limited to no unit)');
    expect(card('Incidents')).toHaveTextContent('Everyone its roles allow');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('follows what a module needs through other modules, as the server does, and stops at a loop', () => {
    const chain = [
      module('a', 'A', { dependsOn: ['b'] }),
      module('b', 'B', { dependsOn: ['c'] }),
      module('c', 'C', { dependsOn: ['a'] }),
      module('d', 'D'),
    ];
    expect(dependenciesOf(chain, 'a').map((m) => m.key)).toEqual(['b', 'c']);
    expect(dependantsOf(chain, 'c').map((m) => m.key)).toEqual(['a', 'b']);
    expect(dependenciesOf(chain, 'd')).toEqual([]);
    // A limit two steps away still limits the module.
    const limited = chain.map((m) => (m.key === 'c' ? { ...m, limitedToUnitIds: ['patrol'] } : m));
    expect(accessLines(limited[0] as AgencyModule, limited, units)).toEqual([
      'No limit of its own',
      'And, as it needs C: only members of Patrol, and of the units beneath it',
    ]);
  });

  it('says when a module switched on is off for a module it needs', () => {
    const all = [
      module('incidents', 'Incidents', { isSwitchedOn: false, isEnabled: false }),
      module('cases', 'Cases', { dependsOn: ['incidents'], isEnabled: false }),
    ];
    expect(moduleState(all[1] as AgencyModule, all)).toBe('Switched on, but off while Incidents is off');
    expect(accessLines(module('x', 'X', { limitedToUnitIds: ['gone'] }), [], units)).toEqual([
      'Only members of a unit not listed, and of the units beneath it',
    ]);
    // Before the units are read, or when they cannot be, a limit is told by its count, never as a unit not listed.
    expect(accessLines(module('x', 'X', { limitedToUnitIds: ['burglary', 'patrol'] }), [], undefined)).toEqual([
      'Only members of 2 units, and of the units beneath them',
    ]);
    expect(accessLines(module('x', 'X', { limitedToUnitIds: ['burglary'] }), [], undefined)).toEqual([
      'Only members of one unit, and of the units beneath it',
    ]);
  });

  it('asks before switching a module off, names the modules that stop with it, and sends the version it read', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    const invalidate = vi.spyOn(client, 'invalidateQueries');
    await u.click(within(card('Incidents')).getByRole('button', { name: 'Switch off Incidents' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Switch off Incidents?' });
    expect(ask).toHaveTextContent('Nothing is deleted, and switching it on again brings everything back.');
    expect(ask).toHaveTextContent('Cases needs it, and is off while it is.');
    expect(within(ask).getByRole('button', { name: 'Keep it on' })).toHaveFocus();
    expect((await axe(ask)).violations).toEqual([]);
    await u.click(within(ask).getByRole('button', { name: 'Switch off' }));
    await waitFor(() => expect(mock.set).toHaveBeenCalledWith('incidents', { enabled: false, expectedVersion: 3, confirmRestrictedAccess: false }));
    expect(
      await screen.findByText('Incidents is switched off, and Cases with it. Nothing is deleted.'),
    ).toBeInTheDocument();
    // The session is read again: the administrator's own permissions, and so the menu, follow the module.
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['session'] });
  });

  it('switches a module on without asking while the server does not, from the version it read', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(within(card('Warrants')).getByRole('button', { name: 'Switch on Warrants' }));
    await waitFor(() => expect(mock.set).toHaveBeenCalledWith('warrants', { enabled: true, expectedVersion: 2, confirmRestrictedAccess: false }));
    expect(await screen.findByText('Warrants is switched on.')).toBeInTheDocument();
  });

  const opening = new ApiProblem(422, {
    title: 'Confirm restricted access',
    status: 422,
    code: 'confirmation-required',
    detail: 'This opens restricted access.',
    permissions: ['warrant.read'],
    opens: [{ permission: 'warrant.read', area: 'Warrants', description: 'See warrants' }],
  });

  it('asks before switching on a module that opens restricted access, and sends it again confirmed', async () => {
    mock.set.mockRejectedValueOnce(opening);
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(within(card('Warrants')).getByRole('button', { name: 'Switch on Warrants' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    expect(within(ask).getByRole('listitem')).toHaveTextContent('Warrants: See warrants');
    expect(mock.set).toHaveBeenCalledTimes(1);
    await u.click(within(ask).getByRole('button', { name: 'Give the access' }));
    await waitFor(() =>
      expect(mock.set).toHaveBeenLastCalledWith('warrants', {
        enabled: true,
        expectedVersion: 2,
        confirmRestrictedAccess: true,
      }),
    );
    expect(await screen.findByText('Warrants is switched on.')).toBeInTheDocument();
  });

  it('changes nothing, and says nothing, when the person does not give the access', async () => {
    mock.set.mockRejectedValueOnce(opening);
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(within(card('Warrants')).getByRole('button', { name: 'Switch on Warrants' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    await u.click(within(ask).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(mock.set).toHaveBeenCalledTimes(1);
    expect(screen.queryByText('Warrants is switched on.')).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
    // The other controls are free again.
    expect(within(card('Incidents')).getByRole('button', { name: 'Switch off Incidents' })).toBeEnabled();
  });

  it('asks about a limit that opens a module to more people over its own dialog, which stays when it is not given', async () => {
    mock.limit.mockRejectedValueOnce(opening).mockRejectedValueOnce(opening);
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(
      within(card('Reports and statistics')).getByRole('button', { name: 'Who uses it (Reports and statistics)' }),
    );
    const dialog = await screen.findByRole('dialog', { name: 'Who uses Reports and statistics' });
    await u.click(within(dialog).getByRole('button', { name: /Who uses it/ }));
    await u.click(await screen.findByRole('option', { name: 'Everyone its roles allow' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await u.click(
      within(await screen.findByRole('alertdialog', { name: 'Give this access?' })).getByRole('button', { name: 'Cancel' }),
    );
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(screen.getByRole('dialog', { name: 'Who uses Reports and statistics' })).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await u.click(
      within(await screen.findByRole('alertdialog', { name: 'Give this access?' })).getByRole('button', {
        name: 'Give the access',
      }),
    );
    await waitFor(() =>
      expect(mock.limit).toHaveBeenLastCalledWith('reports', {
        limited: false,
        unitIds: [],
        expectedVersion: 3,
        confirmRestrictedAccess: true,
      }),
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('shows a change refused for a stale version as the server words it, and reads the modules again', async () => {
    mock.set.mockRejectedValue(
      new ApiProblem(422, {
        title: 'Refused',
        status: 422,
        code: 'refused',
        detail: 'Someone else changed this module meanwhile. Reload and try again.',
      }),
    );
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    const reads = mock.modules.mock.calls.length;
    await u.click(within(card('Warrants')).getByRole('button', { name: 'Switch on Warrants' }));
    expect(
      await screen.findByText('Someone else changed this module meanwhile. Reload and try again.'),
    ).toBeInTheDocument();
    await waitFor(() => expect(mock.modules.mock.calls.length).toBeGreaterThan(reads));
  });

  it('limits a module to units chosen from the active ones, with the version it read', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(within(card('Warrants')).getByRole('button', { name: 'Who uses it (Warrants)' }));
    const dialog = await screen.findByRole('dialog', { name: 'Who uses Warrants' });
    await u.click(within(dialog).getByRole('button', { name: /Who uses it/ }));
    await u.click(await screen.findByRole('option', { name: 'Only members of the units chosen' }));
    const group = within(dialog).getByRole('group', { name: 'Units' });
    // Active units only, in tree order; an inactive one is not offered.
    expect(
      within(group)
        .getAllByRole('checkbox')
        .map((c) => c.closest('label')?.textContent),
    ).toEqual(['Investigations', 'Burglary', 'Patrol']);
    // None chosen yet: saving would hide it from everyone, and the dialog says so.
    expect(
      within(dialog).getByText('No unit is chosen: saving hides Warrants from everyone in the agency'),
    ).toBeInTheDocument();
    await u.click(within(group).getByRole('checkbox', { name: 'Burglary' }));
    expect(within(dialog).queryByText(/No unit is chosen/)).toBeNull();
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.limit).toHaveBeenCalledWith('warrants', { limited: true, unitIds: ['burglary'], expectedVersion: 2, confirmRestrictedAccess: false }),
    );
    expect(await screen.findByText('Warrants is limited to one unit.')).toBeInTheDocument();
  });

  it('hides a module from everyone when limited to no unit', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(within(card('Incidents')).getByRole('button', { name: 'Who uses it (Incidents)' }));
    const dialog = await screen.findByRole('dialog', { name: 'Who uses Incidents' });
    // Cases needs Incidents: the server applies Incidents' limit to it too, and the dialog says so.
    expect(within(dialog).getByText('Cases needs Incidents: a limit here limits it too.')).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: /Who uses it/ }));
    await u.click(await screen.findByRole('option', { name: 'Only members of the units chosen' }));
    expect(
      within(dialog).getByText(
        'No unit is chosen: saving hides Incidents from everyone in the agency, and Cases with it',
      ),
    ).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.limit).toHaveBeenCalledWith('incidents', { limited: true, unitIds: [], expectedVersion: 3, confirmRestrictedAccess: false }),
    );
    expect(await screen.findByText('Incidents is hidden from everyone, and Cases with it.')).toBeInTheDocument();
  });

  it('shows a limit on a module it needs as limiting the module too, never as everyone', async () => {
    mock.modules.mockResolvedValue(
      modules.map((m) => (m.key === 'incidents' ? { ...m, limitedToUnitIds: ['patrol'] } : m)),
    );
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await waitFor(() =>
      expect(card('Cases')).toHaveTextContent(
        'And, as it needs Incidents: only members of Patrol, and of the units beneath it',
      ),
    );
    expect(card('Cases')).toHaveTextContent('No limit of its own');
    expect(card('Cases')).not.toHaveTextContent('Everyone its roles allow');
    // Lifting Cases' own limit leaves Incidents' in force, and the dialog and the notice say so.
    await u.click(within(card('Cases')).getByRole('button', { name: 'Who uses it (Cases)' }));
    const dialog = await screen.findByRole('dialog', { name: 'Who uses Cases' });
    expect(
      within(dialog).getByText('The limit on Incidents, which Cases needs, applies to it whatever is chosen here.'),
    ).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(
      await screen.findByText(
        'Cases has no limit of its own; the limit on Incidents, which it needs, still applies to it.',
      ),
    ).toBeInTheDocument();
  });

  it('says a module switched on stays off while a module it needs is off', async () => {
    mock.modules.mockResolvedValue([
      module('incidents', 'Incidents', { isSwitchedOn: false, isEnabled: false, version: 5 }),
      module('cases', 'Cases', { dependsOn: ['incidents'], isSwitchedOn: false, isEnabled: false, version: 2 }),
    ]);
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(within(card('Cases')).getByRole('button', { name: 'Switch on Cases' }));
    expect(await screen.findByText('Cases is switched on, but stays off while Incidents is off.')).toBeInTheDocument();
  });

  it('lets one switch through at a time: the other controls wait while it is under way', async () => {
    let finish: (v: unknown) => void = () => {};
    mock.set.mockReturnValue(new Promise((resolve) => (finish = resolve)));
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(within(card('Warrants')).getByRole('button', { name: 'Switch on Warrants' }));
    await waitFor(() =>
      expect(within(card('Incidents')).getByRole('button', { name: 'Switch off Incidents' })).toBeDisabled(),
    );
    expect(within(card('Incidents')).getByRole('button', { name: 'Who uses it (Incidents)' })).toBeDisabled();
    expect(within(card('Warrants')).getByRole('button', { name: 'Who uses it (Warrants)' })).toBeDisabled();
    finish({ key: 'warrants', version: 3 });
    await waitFor(() =>
      expect(within(card('Incidents')).getByRole('button', { name: 'Switch off Incidents' })).toBeEnabled(),
    );
  });

  it('lifts a limit, sending no units', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(
      within(card('Reports and statistics')).getByRole('button', { name: 'Who uses it (Reports and statistics)' }),
    );
    const dialog = await screen.findByRole('dialog', { name: 'Who uses Reports and statistics' });
    const group = within(dialog).getByRole('group', { name: 'Units' });
    expect(within(group).getByRole('checkbox', { name: 'Burglary' })).toBeChecked();
    expect(within(group).getByRole('checkbox', { name: 'Patrol' })).toBeChecked();
    await u.click(within(dialog).getByRole('button', { name: /Who uses it/ }));
    await u.click(await screen.findByRole('option', { name: 'Everyone its roles allow' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.limit).toHaveBeenCalledWith('reports', { limited: false, unitIds: [], expectedVersion: 3, confirmRestrictedAccess: false }),
    );
    expect(await screen.findByText('Reports and statistics is used by everyone its roles allow.')).toBeInTheDocument();
  });

  it('keeps an inactive unit already in a limit offered, and does not send it, so it can be taken out', async () => {
    mock.modules.mockResolvedValue([
      module('reports', 'Reports and statistics', { limitedToUnitIds: ['old', 'patrol'] }),
    ]);
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(screen.getByRole('button', { name: 'Who uses it (Reports and statistics)' }));
    const dialog = await screen.findByRole('dialog', { name: 'Who uses Reports and statistics' });
    const group = within(dialog).getByRole('group', { name: 'Units' });
    const old = within(group).getByRole('checkbox', { name: 'Old unit (inactive: take it out)' });
    expect(old).toBeChecked();
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(
      await within(dialog).findByText('Take out Old unit: a module is limited only to active units.'),
    ).toBeInTheDocument();
    expect(mock.limit).not.toHaveBeenCalled();
    await u.click(old);
    expect(old).not.toBeChecked();
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.limit).toHaveBeenCalledWith('reports', { limited: true, unitIds: ['patrol'], expectedVersion: 3, confirmRestrictedAccess: false }),
    );
  });

  it('sends no more than 100 units in one limit', async () => {
    const many = Array.from({ length: 101 }, (_, i) => unit(`u${i}`, `Unit ${String(i).padStart(3, '0')}`, null));
    mock.units.mockResolvedValue(many);
    mock.modules.mockResolvedValue([
      module('reports', 'Reports and statistics', { limitedToUnitIds: many.map((m) => m.id) }),
    ]);
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(screen.getByRole('button', { name: 'Who uses it (Reports and statistics)' }));
    const dialog = await screen.findByRole('dialog', { name: 'Who uses Reports and statistics' });
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Choose 100 units or fewer.')).toBeInTheDocument();
    expect(mock.limit).not.toHaveBeenCalled();
  });

  it('says when a module changed meanwhile, and starts again from its newest version', async () => {
    mock.limit.mockRejectedValueOnce(
      new ApiProblem(422, {
        title: 'Refused',
        status: 422,
        code: 'refused',
        detail: 'Someone else changed this module meanwhile. Reload and try again.',
      }),
    );
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(
      within(card('Reports and statistics')).getByRole('button', { name: 'Who uses it (Reports and statistics)' }),
    );
    const dialog = await screen.findByRole('dialog', { name: 'Who uses Reports and statistics' });
    // Meanwhile someone else lifted the limit: the list read after the refusal holds version 4.
    mock.modules.mockResolvedValue(
      modules.map((m) => (m.key === 'reports' ? { ...m, limitedToUnitIds: null, version: 4 } : m)),
    );
    await u.click(
      within(within(dialog).getByRole('group', { name: 'Units' })).getByRole('checkbox', { name: 'Patrol' }),
    );
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(
      await within(dialog).findByText('Someone else changed this module meanwhile. Reload and try again.'),
    ).toBeInTheDocument();
    expect(await within(dialog).findByText('Someone else changed this module meanwhile')).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Show the newest version' }));
    // The newest version: no limit, so everyone its roles allow, and no units to choose.
    expect(within(dialog).queryByRole('group', { name: 'Units' })).toBeNull();
    expect(within(dialog).queryByText('Someone else changed this module meanwhile')).toBeNull();
    await u.click(within(dialog).getByRole('button', { name: /Who uses it/ }));
    await u.click(await screen.findByRole('option', { name: 'Only members of the units chosen' }));
    await u.click(
      within(within(dialog).getByRole('group', { name: 'Units' })).getByRole('checkbox', { name: 'Patrol' }),
    );
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.limit).toHaveBeenLastCalledWith('reports', {
        limited: true,
        unitIds: ['patrol'],
        expectedVersion: 4,
        confirmRestrictedAccess: false,
      }),
    );
  });

  it('shows a refusal of a limit as the server words it, in the dialog', async () => {
    mock.limit.mockRejectedValue(
      new ApiProblem(422, {
        title: 'Refused',
        status: 422,
        code: 'refused',
        detail: 'Limit a module only to active units of the agency.',
      }),
    );
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Modules' });
    await u.click(
      within(card('Reports and statistics')).getByRole('button', { name: 'Who uses it (Reports and statistics)' }),
    );
    const dialog = await screen.findByRole('dialog', { name: 'Who uses Reports and statistics' });
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Limit a module only to active units of the agency.')).toBeInTheDocument();
  });
});
