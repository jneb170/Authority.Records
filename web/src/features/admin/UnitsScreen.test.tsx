// The units screen mounted with the API replaced: the tree, the selected unit's panel, what each change sends, members on
// the agency's date, the default restriction only for record.restrict and its categories, and refusals shown as the server
// words them (1.3 PR 3's separation rules, a unit still in use).
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { OrgUnit, UnitMember } from './api';

const mock = vi.hoisted(() => ({
  units: vi.fn<() => Promise<OrgUnit[]>>(),
  members: vi.fn<(id: string, on: string, beneath: boolean) => Promise<UnitMember[]>>(),
  create: vi.fn(),
  update: vi.fn(),
  deactivate: vi.fn(),
  reactivate: vi.fn(),
  restrict: vi.fn(),
  navigate: vi.fn(),
  permissions: [] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    search,
    className,
    'aria-current': current,
  }: {
    children: ReactNode;
    search: { unit: string };
    className?: string;
    'aria-current'?: 'page';
  }) => (
    <a href={`/app/admin/units?unit=${search.unit}`} aria-current={current} className={className}>
      {children}
    </a>
  ),
  useNavigate: () => mock.navigate,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago' }, error: null }),
}));
// Tested on its own (UnitScopeReadiness.test.tsx).
vi.mock('./UnitScopeReadiness', () => ({ UnitScopeReadiness: () => null }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  unitsQuery: { queryKey: ['admin', 'units'], queryFn: () => mock.units() },
  unitMembersQuery: (id: string, on: string, beneath: boolean) => ({
    queryKey: ['admin', 'units', id, 'members', on, beneath],
    queryFn: () => mock.members(id, on, beneath),
  }),
  createUnit: (...args: unknown[]) => mock.create(...args) as unknown,
  updateUnit: (...args: unknown[]) => mock.update(...args) as unknown,
  deactivateUnit: (...args: unknown[]) => mock.deactivate(...args) as unknown,
  reactivateUnit: (...args: unknown[]) => mock.reactivate(...args) as unknown,
  setUnitDefaultRestriction: (...args: unknown[]) => mock.restrict(...args) as unknown,
}));

const { UnitsScreen } = await import('./UnitsScreen');

const unit = (id: string, name: string, parentId: string | null, over: Partial<OrgUnit> = {}): OrgUnit => ({
  id,
  parentId,
  name,
  code: null,
  kind: 0,
  typeLabel: null,
  isActive: true,
  depth: parentId ? 1 : 0,
  version: 4,
  defaultRestriction: null,
  ...over,
});

const units = [
  unit('inv', 'Investigations', null),
  unit('old', 'Old unit', null, { isActive: false }),
  unit('patrol', 'Patrol', null, { kind: 1, typeLabel: 'Bureau', code: 'PAT' }),
  unit('north', 'North', 'patrol'),
];

const member: UnitMember = {
  userId: 'u9',
  displayName: 'Sam Ortiz',
  assignment: {
    id: 'a1',
    userId: 'u9',
    unitId: 'north',
    unitName: 'North',
    position: 1,
    kind: 0,
    shiftId: 's1',
    shiftName: 'Days',
    startsOn: '2026-01-01',
    endsOn: null,
    isCancelled: false,
    isCurrent: true,
    version: 1,
  },
};

function show(selected?: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <UnitsScreen selected={selected} />
    </QueryClientProvider>,
  );
}

const refusal = (status: number, code: string, detail: string) =>
  new ApiProblem(status, { title: status === 403 ? 'Forbidden' : 'Refused', status, code, detail });

beforeEach(() => {
  mock.permissions = ['admin.org', 'config.read'];
  mock.units.mockReset().mockResolvedValue(units);
  mock.members.mockReset().mockResolvedValue([member]);
  mock.create.mockReset().mockResolvedValue({ id: 'new' });
  mock.update.mockReset().mockResolvedValue({ version: 5 });
  mock.deactivate.mockReset().mockResolvedValue(undefined);
  mock.reactivate.mockReset().mockResolvedValue(undefined);
  mock.restrict.mockReset().mockResolvedValue(undefined);
  mock.navigate.mockReset();
});

afterEach(() => {
  vi.useRealTimers();
});

describe('the units screen', () => {
  it('shows the structure as nested lists, parents before children, inactive units kept and marked, and passes axe', async () => {
    const { container } = show();
    const tree = await screen.findByRole('list', { name: 'Units' });
    const top = within(tree)
      .getAllByRole('listitem')
      .filter((li) => li.parentElement === tree);
    expect(top.map((li) => within(li).getAllByRole('link')[0]?.textContent)).toEqual(['Investigations', 'Old unit', 'Patrol']);
    const patrol = top[2] as HTMLElement;
    expect(patrol).toHaveTextContent('Bureau (division) · PAT');
    expect(within(within(patrol).getByRole('list')).getByRole('link', { name: 'North' })).toBeInTheDocument();
    expect(top[1]).toHaveTextContent('Unit · Inactive');
    expect(screen.getByRole('heading', { level: 2, name: 'No unit chosen' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it("opens the selected unit's panel and lists its members on the agency's date, not the browser's", async () => {
    // 03:00 UTC on 10 December: still 9 December in Chicago, the agency's zone.
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(Date.UTC(2026, 11, 10, 3, 0));
    const { container } = show('north');
    expect(await screen.findByRole('heading', { level: 2, name: 'North' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'North' })).toHaveAttribute('aria-current', 'page');
    expect(screen.getByRole('link', { name: 'Patrol' })).not.toHaveAttribute('aria-current');
    const members = await screen.findByRole('list', { name: 'Members on Dec 9, 2026' });
    expect(members).toHaveTextContent('Sam Ortiz');
    expect(members).toHaveTextContent('Supervisor · Primary · Days · from Jan 1, 2026');
    expect(mock.members).toHaveBeenCalledWith('north', '2026-12-09', false);

    fireEvent.change(screen.getByLabelText(/^On/), { target: { value: '2026-11-30' } });
    await waitFor(() => expect(mock.members).toHaveBeenCalledWith('north', '2026-11-30', false));
    await userEvent.setup().click(screen.getByRole('checkbox', { name: 'Include the units beneath it' }));
    await waitFor(() => expect(mock.members).toHaveBeenCalledWith('north', '2026-11-30', true));
    await screen.findByRole('list', { name: 'Members on Nov 30, 2026' });
    expect((await axe(container)).violations).toEqual([]);
  });

  it('moves a unit with the version it read, and shows the separation refusal as the server words it', async () => {
    const detail =
      'You are assigned to this unit or a unit beneath it, or the move would bring it within your own unit or division, so someone else must move it or change its kind.';
    mock.update.mockRejectedValue(refusal(403, 'forbidden', detail));
    const u = userEvent.setup();
    show('north');
    await u.click(await screen.findByRole('button', { name: 'Move' }));
    const dialog = await screen.findByRole('dialog', { name: 'Move "North"' });
    expect(dialog).toHaveTextContent('Now under Patrol.');
    await u.click(within(dialog).getByRole('button', { name: /Under/ }));
    // Never the unit itself, nor an inactive unit.
    expect(screen.queryByRole('option', { name: 'North' })).toBeNull();
    expect(screen.queryByRole('option', { name: /Old unit/ })).toBeNull();
    await u.click(await screen.findByRole('option', { name: 'Investigations' }));
    await u.click(within(dialog).getByRole('button', { name: 'Move' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenCalledWith('north', {
        name: 'North',
        code: null,
        kind: 0,
        typeLabel: null,
        parentId: 'inv',
        expectedVersion: 4,
        confirmRestrictedAccess: false,
      }),
    );
    expect(await within(dialog).findByText('You do not have permission to do that')).toBeInTheDocument();
    expect(within(dialog).getByText(detail)).toBeInTheDocument();
    // The units are read again, so the next try starts from what the unit is now.
    await waitFor(() => expect(mock.units).toHaveBeenCalledTimes(2));
  });

  it('asks before a move that opens a limited module, and moves the unit once the access is given', async () => {
    mock.update.mockRejectedValueOnce(
      new ApiProblem(422, {
        title: 'Confirm restricted access',
        status: 422,
        code: 'confirmation-required',
        permissions: ['case.read'],
        opens: [{ permission: 'case.read', area: 'Cases', description: 'See cases' }],
      }),
    );
    const u = userEvent.setup();
    show('north');
    await u.click(await screen.findByRole('button', { name: 'Move' }));
    const dialog = await screen.findByRole('dialog', { name: 'Move "North"' });
    await u.click(within(dialog).getByRole('button', { name: /Under/ }));
    await u.click(await screen.findByRole('option', { name: 'Investigations' }));
    await u.click(within(dialog).getByRole('button', { name: 'Move' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    expect(ask).toHaveTextContent('Cases: See cases');
    await u.click(within(ask).getByRole('button', { name: 'Give the access' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenLastCalledWith(
        'north',
        expect.objectContaining({ parentId: 'inv', expectedVersion: 4, confirmRestrictedAccess: true }),
      ),
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('offers the newest version after a refusal for a unit changed meanwhile, and saves from it', async () => {
    const meanwhile = 'Someone else changed this unit at the same time. Reload the units and try again.';
    mock.update.mockRejectedValueOnce(refusal(422, 'refused', meanwhile));
    const u = userEvent.setup();
    show('north');
    await u.click(await screen.findByRole('button', { name: 'Change details' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change "North"' });
    // Someone else renames it and gives it a code (version 6) while this dialog is open.
    mock.units.mockResolvedValue(units.map((x) => (x.id === 'north' ? { ...x, name: 'North side', code: 'N', version: 6 } : x)));
    const name = within(dialog).getByRole('textbox', { name: /^Name/ });
    await u.clear(name);
    await u.type(name, 'North district');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText(meanwhile)).toBeInTheDocument();
    await u.click(await within(dialog).findByRole('button', { name: 'Show the newest version' }));
    expect(name).toHaveValue('North side');
    expect(name).toHaveFocus();
    expect(screen.getByRole('dialog', { name: 'Change "North side"' })).toBe(dialog);
    expect(within(dialog).getByRole('textbox', { name: /^Code/ })).toHaveValue('N');
    await u.clear(name);
    await u.type(name, 'North district');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenLastCalledWith('north', {
        name: 'North district',
        code: 'N',
        kind: 0,
        typeLabel: null,
        parentId: 'patrol',
        expectedVersion: 6,
        confirmRestrictedAccess: false,
      }),
    );
  });

  it('sends no move to where the unit already is', async () => {
    const u = userEvent.setup();
    show('north');
    await u.click(await screen.findByRole('button', { name: 'Move' }));
    const dialog = await screen.findByRole('dialog', { name: 'Move "North"' });
    await u.click(within(dialog).getByRole('button', { name: 'Move' }));
    expect(await within(dialog).findByText('Choose a place other than where it is now.')).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByRole('button', { name: /Under/ })).toHaveFocus());
    expect(mock.update).not.toHaveBeenCalled();
  });

  it('moves the focus to the name when a new unit has none', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'New unit' }));
    const dialog = await screen.findByRole('dialog', { name: 'New unit' });
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /^Name/ })).toHaveFocus());
    expect(mock.create).not.toHaveBeenCalled();
  });

  it('shows the refusal to deactivate a unit still in use as the server words it', async () => {
    mock.deactivate.mockRejectedValue(refusal(422, 'unit.assigned', 'End or cancel the assignments to this unit first.'));
    const u = userEvent.setup();
    show('north');
    await u.click(await screen.findByRole('button', { name: 'Deactivate' }));
    // Read again after the refusal, the unit is now inactive (someone else deactivated it): the message still names what was asked.
    mock.units.mockResolvedValue(units.map((x) => (x.id === 'north' ? { ...x, isActive: false, version: 5 } : x)));
    expect(await screen.findByText('Could not deactivate the unit')).toBeInTheDocument();
    expect(screen.getByText('End or cancel the assignments to this unit first.')).toBeInTheDocument();
    expect(mock.deactivate).toHaveBeenCalledWith('north');
  });

  it('reactivates an inactive unit', async () => {
    const u = userEvent.setup();
    show('old');
    await u.click(await screen.findByRole('button', { name: 'Reactivate' }));
    await waitFor(() => expect(mock.reactivate).toHaveBeenCalledWith('old'));
    expect(await screen.findByText('Old unit is active again.')).toBeInTheDocument();
    // A later refused change does not stand beside the earlier success.
    mock.reactivate.mockRejectedValue(refusal(422, 'unit.parent-inactive', 'Reactivate the unit above it first.'));
    await u.click(screen.getByRole('button', { name: 'Reactivate' }));
    expect(await screen.findByText('Reactivate the unit above it first.')).toBeInTheDocument();
    expect(screen.queryByText('Old unit is active again.')).toBeNull();
  });

  it('adds a unit under the selected one, and selects it', async () => {
    const u = userEvent.setup();
    show('patrol');
    await u.click(await screen.findByRole('button', { name: 'New unit' }));
    const dialog = await screen.findByRole('dialog', { name: 'New unit' });
    await u.type(within(dialog).getByRole('textbox', { name: /^Name/ }), ' Traffic ');
    await u.type(within(dialog).getByRole('textbox', { name: /^Code/ }), 'TRF');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.create).toHaveBeenCalledWith({ name: 'Traffic', code: 'TRF', kind: 0, typeLabel: null, parentId: 'patrol' }),
    );
    await waitFor(() => expect(mock.navigate).toHaveBeenCalledWith({ to: '/admin/units', search: { unit: 'new' } }));
    expect(await screen.findByText('Traffic is added.')).toBeInTheDocument();
  });

  it("puts the server's validation refusal on its field and keeps what was typed", async () => {
    mock.create.mockRejectedValue(
      new ApiProblem(400, { title: 'Validation', status: 400, code: 'validation', errors: { Code: ['Too long.'] } }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'New unit' }));
    const dialog = await screen.findByRole('dialog', { name: 'New unit' });
    await u.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Traffic');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Too long.')).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /^Code/ })).toHaveAttribute('aria-invalid', 'true');
    expect(within(dialog).getByRole('textbox', { name: /^Name/ })).toHaveValue('Traffic');
  });

  it('hides the default restriction from a holder of admin.org without record.restrict', async () => {
    show('north');
    await screen.findByRole('heading', { level: 2, name: 'North' });
    expect(screen.queryByRole('heading', { name: 'Default restriction' })).toBeNull();
    expect(screen.getByText('No restriction from their creation')).toBeInTheDocument();
    expect(mock.restrict).not.toHaveBeenCalled();
  });

  it('offers a holder of record.restrict only the categories they hold, and asks for a reason', async () => {
    mock.permissions = ['admin.org', 'config.read', 'record.restrict', 'restricted.sensitive'];
    const u = userEvent.setup();
    show('north');
    const section = (await screen.findByRole('heading', { name: 'Default restriction' })).closest('section') as HTMLElement;
    await u.click(within(section).getByRole('button', { name: /Its new records are/ }));
    const options = (await screen.findAllByRole('option')).map((o) => o.textContent);
    expect(options).toEqual(['No restriction', 'Sensitive from their creation']);
    await u.click(screen.getByRole('option', { name: 'Sensitive from their creation' }));
    await u.click(within(section).getByRole('button', { name: 'Save the default restriction' }));
    expect(await within(section).findByText('Give the reason.')).toBeInTheDocument();
    expect(mock.restrict).not.toHaveBeenCalled();
    await u.type(within(section).getByRole('textbox', { name: /^Reason/ }), 'Vice detail');
    await u.click(within(section).getByRole('button', { name: 'Save the default restriction' }));
    await waitFor(() => expect(mock.restrict).toHaveBeenCalledWith('north', { category: 'Sensitive', reason: 'Vice detail' }));
    expect(await screen.findByText("North's new records are Sensitive from their creation.")).toBeInTheDocument();
  });

  it('sends no clearing of a restriction the unit does not carry', async () => {
    mock.permissions = ['admin.org', 'config.read', 'record.restrict', 'restricted.sensitive'];
    const u = userEvent.setup();
    show('north');
    const section = (await screen.findByRole('heading', { name: 'Default restriction' })).closest('section') as HTMLElement;
    await u.type(within(section).getByRole('textbox', { name: /^Reason/ }), 'Tidying');
    await u.click(within(section).getByRole('button', { name: 'Save the default restriction' }));
    expect(
      await within(section).findByText('Its records already carry no restriction. Choose one to set.'),
    ).toBeInTheDocument();
    expect(mock.restrict).not.toHaveBeenCalled();
  });

  it('leaves a restriction in a category the user does not hold to its holders', async () => {
    mock.permissions = ['admin.org', 'config.read', 'record.restrict', 'restricted.sensitive'];
    mock.units.mockResolvedValue([unit('ia', 'Internal Affairs', null, { defaultRestriction: 'Internal' })]);
    show('ia');
    const section = (await screen.findByRole('heading', { name: 'Default restriction' })).closest('section') as HTMLElement;
    expect(section).toHaveTextContent('Only a holder of the permission for Internal records can change or clear that.');
    expect(within(section).queryByRole('button')).toBeNull();
  });

  it('offers a holder of record.restrict alone no restriction to set', async () => {
    mock.permissions = ['admin.org', 'config.read', 'record.restrict'];
    show('north');
    const section = (await screen.findByRole('heading', { name: 'Default restriction' })).closest('section') as HTMLElement;
    expect(section).toHaveTextContent('Setting one needs the permission for Sensitive or Internal records as well.');
    expect(within(section).queryByRole('button')).toBeNull();
  });

  it('says so when the unit in the address is not in the structure', async () => {
    show('5d1f0000-0000-4000-8000-000000000000');
    expect(await screen.findByRole('heading', { level: 2, name: 'Unit not found' })).toBeInTheDocument();
  });

  it('offers nothing and reads nothing without admin.org', async () => {
    mock.permissions = ['config.read'];
    show();
    expect(await screen.findByText("Your role cannot manage the agency's structure.")).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New unit' })).toBeNull();
    expect(mock.units).not.toHaveBeenCalled();
  });
});
