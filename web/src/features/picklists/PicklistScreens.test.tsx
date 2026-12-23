// The Picklists screens (classic retirement B5) mounted with the API replaced: the list in its groups and the search; one
// list's items with Add item, Change, Switch off and on and what each sends; the required setting; the NCIC table offered
// only to admin.code-tables, and what a load reports; the default items a list lacks, and adding them; a type that is not a picklist; a long list's filter and cap; and the
// server's refusals shown as they come, on their fields where they name one.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { NcicImportResult, PicklistItem, PicklistList, PicklistRegion } from './api';

const mock = vi.hoisted(() => ({
  lists: vi.fn(),
  items: vi.fn(),
  setting: vi.fn(),
  region: vi.fn(),
  add: vi.fn(),
  update: vi.fn(),
  active: vi.fn(),
  required: vi.fn(),
  ncic: vi.fn(),
  defaults: vi.fn(),
  permissions: [] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'u', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({
  Link: ({
    to,
    params,
    children,
    className,
  }: {
    to: string;
    params?: { type: string };
    children: ReactNode;
    className?: string;
  }) => (
    <a href={`/app${params ? to.replace('$type', params.type) : to}`} className={className}>
      {children}
    </a>
  ),
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: { timeZoneId: 'America/Chicago', hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' } },
    error: null,
  }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  picklistListsQuery: { queryKey: ['picklists', 'admin', 'lists'], queryFn: () => mock.lists() as unknown },
  picklistItemsQuery: (type: string) => ({
    queryKey: ['picklists', 'admin', 'items', type],
    queryFn: () => mock.items(type) as unknown,
  }),
  picklistSettingQuery: (type: string) => ({
    queryKey: ['picklists', type, 'setting'],
    queryFn: () => mock.setting(type) as unknown,
  }),
  picklistRegionQuery: (type: string) => ({
    queryKey: ['picklists', 'admin', 'region', type],
    queryFn: () => mock.region(type) as unknown,
  }),
  addPicklistItem: (...args: unknown[]) => mock.add(...args) as unknown,
  updatePicklistItem: (...args: unknown[]) => mock.update(...args) as unknown,
  setPicklistItemActive: (...args: unknown[]) => mock.active(...args) as unknown,
  setPicklistRequired: (...args: unknown[]) => mock.required(...args) as unknown,
  addMissingDefaults: (...args: unknown[]) => mock.defaults(...args) as unknown,
  importNcicTable: (...args: unknown[]) => mock.ncic(...args) as unknown,
}));

const { PicklistListsScreen } = await import('./PicklistListsScreen');
const { PicklistItemsScreen, notInTableShown } = await import('./PicklistItemsScreen');

const list = (type: string, over: Partial<PicklistList> = {}): PicklistList => ({
  type,
  displayName: type,
  description: `${type} values used on records.`,
  groupKey: 'mni',
  groupName: 'Master Name Index',
  groupDescription: 'Person descriptors.',
  groupTag: 'MNI',
  ncicTable: null,
  fromRegion: false,
  regionLocked: false,
  missingDefaults: [],
  ...over,
});

const lists = [
  list('Court', {
    groupKey: 'records',
    groupName: 'Records and Case Processing',
    groupDescription: 'Workflow lists.',
    groupTag: 'Workflow',
  }),
  list('EyeColor', {
    displayName: 'Eye Color',
    ncicTable: { field: 'EYE', title: 'Eye colour', codeCount: 12, source: 'NIEM 6.0 (April 2025)' },
  }),
  list('Race'),
];

const item = (value: string, sortOrder: number, over: Partial<PicklistItem> = {}): PicklistItem => ({
  id: `id-${value}`,
  jurisdictionId: 'j',
  agencyId: 'a',
  picklistType: 'EyeColor',
  value,
  label: `${value} eyes`,
  sortOrder,
  isActive: true,
  isSystemDefault: false,
  cannotBeSwitchedOff: false,
  ...over,
});

function show(ui: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{ui}</QueryClientProvider>);
}

beforeEach(() => {
  mock.permissions = ['admin.picklists', 'admin.code-tables', 'picklist.read'];
  mock.lists.mockReset().mockResolvedValue(lists);
  mock.items
    .mockReset()
    .mockResolvedValue([
      item('BRO', 2),
      item('BLU', 1, { isSystemDefault: true }),
      item('MAR', 3, { isActive: false }),
    ]);
  mock.setting.mockReset().mockResolvedValue({ picklistType: 'EyeColor', isRequired: false });
  mock.add.mockReset().mockResolvedValue({ id: 'new' });
  mock.update.mockReset().mockResolvedValue(undefined);
  mock.active.mockReset().mockResolvedValue(undefined);
  mock.required.mockReset().mockResolvedValue(undefined);
  mock.ncic.mockReset();
  mock.defaults.mockReset();
  mock.region.mockReset();
});

describe('the picklists list', () => {
  it('lists each picklist in its group, linking to its items, and passes axe', async () => {
    const { container } = show(<PicklistListsScreen />);
    const records = await screen.findByRole('region', { name: 'Records and Case Processing' });
    expect(within(records).getByRole('link', { name: 'Court' })).toHaveAttribute('href', '/app/admin/picklists/Court');
    const names = screen.getByRole('region', { name: 'Master Name Index' });
    expect(
      within(names)
        .getAllByRole('link')
        .map((l) => l.textContent),
    ).toEqual(['Eye Color', 'Race']);
    expect(names).toHaveTextContent('NCIC EYE');
    expect(names).not.toHaveTextContent(/region/i);
    expect(screen.getByText('3 picklists in 2 groups.')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('finds a picklist by what is typed, and says when nothing matches', async () => {
    const u = userEvent.setup();
    show(<PicklistListsScreen />);
    const find = await screen.findByRole('searchbox', { name: /^Find a picklist/ });
    await u.type(find, 'eye');
    await waitFor(() => expect(screen.getByText('1 of 3 picklists match.')).toBeInTheDocument());
    expect(screen.queryByRole('region', { name: 'Records and Case Processing' })).toBeNull();
    await u.type(find, 'zzz');
    expect(await screen.findByText(/No picklists match that search/)).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Clear' }));
    expect(await screen.findByText('3 picklists in 2 groups.')).toBeInTheDocument();
    // Clear takes itself away: the focus goes back to the box, not to the page.
    expect(find).toHaveFocus();
  });

  it('shows a refused read as it comes', async () => {
    mock.lists.mockRejectedValue(
      new ApiProblem(403, {
        status: 403,
        code: 'forbidden',
        title: 'Forbidden',
        detail: 'Your role cannot read picklists.',
      }),
    );
    show(<PicklistListsScreen />);
    expect(await screen.findByRole('alert')).toHaveTextContent('Your role cannot read picklists.');
  });
});

describe('a picklist', () => {
  it('lists its items in order, switched-off ones too and marked in words, and passes axe', async () => {
    const { container } = show(<PicklistItemsScreen type="EyeColor" />);
    const table = await screen.findByRole('grid', { name: 'Items' });
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows.map((r) => within(r).getAllByRole('rowheader')[0]?.textContent)).toEqual([
      'BLU eyes',
      'BRO eyes',
      'MAR eyes',
    ]);
    expect(rows[0]).toHaveTextContent('System default');
    expect(rows[2]).toHaveTextContent('Off');
    expect(within(rows[2] as HTMLElement).getByRole('button', { name: 'Switch on MAR eyes' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'Eye Color' })).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Breadcrumb' })).toHaveTextContent('Picklists');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says which items came from the region, and what it calls one the agency calls something else', async () => {
    const given: PicklistRegion = {
      published: true,
      locked: false,
      items: [
        { itemId: 'id-BLU', label: 'Region blue', isActive: true, ownLabel: null },
        { itemId: 'id-BRO', label: 'BRO eyes', isActive: true, ownLabel: null },
      ],
    };
    mock.lists.mockResolvedValue([list('EyeColor', { displayName: 'Eye Color', fromRegion: true })]);
    mock.region.mockResolvedValue(given);
    show(<PicklistItemsScreen type="EyeColor" />);
    expect(await screen.findByText(/Your region publishes this list/)).toBeInTheDocument();
    const rows = within(await screen.findByRole('grid', { name: 'Items' }))
      .getAllByRole('row')
      .slice(1);
    await waitFor(() => expect(rows[0]).toHaveTextContent('Region: Region blue'));
    expect(rows[1]).toHaveTextContent('From the region');
    expect(rows[1]).not.toHaveTextContent('Region:');
    expect(rows[2]).not.toHaveTextContent('From the region');
    expect(screen.getByRole('button', { name: /Add item/ })).toBeInTheDocument();
  });

  it('shows a list the region has locked without the ways to change it, and what the lock put aside', async () => {
    mock.lists.mockResolvedValue([
      list('EyeColor', { displayName: 'Eye Color', fromRegion: true, regionLocked: true }),
    ]);
    mock.region.mockResolvedValue({
      published: true,
      locked: true,
      items: [{ itemId: 'id-BLU', label: 'BLU eyes', isActive: true, ownLabel: 'Our blue' }],
    } satisfies PicklistRegion);
    const { container } = show(<PicklistItemsScreen type="EyeColor" />);
    expect(await screen.findByText('Locked by your region')).toBeInTheDocument();
    expect(await screen.findByText(/“Our blue” for BLU eyes/)).toBeInTheDocument();
    await screen.findByRole('grid', { name: 'Items' });
    for (const name of [/Add item/, /^Change/, /^Switch/])
      expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
    // Whether a value is required is still the agency's.
    expect(await screen.findByRole('checkbox', { name: /Required on the record pages/ })).toBeEnabled();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('finds the list ignoring the case of the address, and reads it by its own type', async () => {
    show(<PicklistItemsScreen type="eyecolor" />);
    expect(await screen.findByRole('heading', { level: 1, name: 'Eye Color' })).toBeInTheDocument();
    expect(mock.items).toHaveBeenCalledWith('EyeColor');
  });

  it('says a type that names no picklist is not one, and reads nothing for it', async () => {
    show(<PicklistItemsScreen type="Nope" />);
    expect(await screen.findByRole('heading', { level: 1, name: 'Not a picklist' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Choose one from the picklists' })).toHaveAttribute(
      'href',
      '/app/admin/picklists',
    );
    expect(mock.items).not.toHaveBeenCalled();
  });

  it('adds an item after the last one, trimmed, and says so', async () => {
    const u = userEvent.setup();
    show(<PicklistItemsScreen type="EyeColor" />);
    await u.click(await screen.findByRole('button', { name: /^Add item/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Add an item to Eye Color' });
    const code = within(dialog).getByRole('textbox', { name: /^Code/ });
    await waitFor(() => expect(code).toHaveFocus());
    expect(within(dialog).getByRole('textbox', { name: /^Order/ })).toHaveValue('4');
    await u.type(code, ' GRN ');
    await u.type(within(dialog).getByRole('textbox', { name: /^Label/ }), 'Green');
    await u.click(within(dialog).getByRole('button', { name: 'Add' }));
    await waitFor(() =>
      expect(mock.add).toHaveBeenCalledWith('EyeColor', { value: 'GRN', label: 'Green', sortOrder: 4 }),
    );
    expect(await screen.findByText('“Green” is added to Eye Color.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('checks the add form before sending, and puts the server’s refusal on its field', async () => {
    const u = userEvent.setup();
    mock.add.mockRejectedValue(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        title: 'Invalid',
        errors: { Value: ['An item with this code is already in the list.'] },
      }),
    );
    show(<PicklistItemsScreen type="EyeColor" />);
    await u.click(await screen.findByRole('button', { name: /^Add item/ }));
    const dialog = await screen.findByRole('dialog');
    await u.clear(within(dialog).getByRole('textbox', { name: /^Order/ }));
    await u.click(within(dialog).getByRole('button', { name: 'Add' }));
    expect(within(dialog).getByText('Enter the code.')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter the label.')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter the order as a whole number, such as 10.')).toBeInTheDocument();
    expect(mock.add).not.toHaveBeenCalled();
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /^Code/ })).toHaveFocus());

    await u.type(within(dialog).getByRole('textbox', { name: /^Code/ }), 'BRO');
    await u.type(within(dialog).getByRole('textbox', { name: /^Label/ }), 'Brown');
    await u.type(within(dialog).getByRole('textbox', { name: /^Order/ }), '5');
    await u.click(within(dialog).getByRole('button', { name: 'Add' }));
    expect(await within(dialog).findByText('An item with this code is already in the list.')).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /^Code/ })).toHaveAttribute('aria-invalid', 'true');
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /^Code/ })).toHaveFocus());
  });

  it('changes an item’s label and place, never its code', async () => {
    const u = userEvent.setup();
    show(<PicklistItemsScreen type="EyeColor" />);
    await u.click(await screen.findByRole('button', { name: 'Change BRO eyes' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change “BRO eyes”' });
    expect(within(dialog).queryByRole('textbox', { name: /^Code/ })).toBeNull();
    expect(dialog).toHaveTextContent('Code BRO. A code never changes');
    const label = within(dialog).getByRole('textbox', { name: /^Label/ });
    await u.clear(label);
    await u.type(label, 'Brown');
    const order = within(dialog).getByRole('textbox', { name: /^Order/ });
    await u.clear(order);
    await u.type(order, '7');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenCalledWith('id-BRO', { label: 'Brown', sortOrder: 7 }));
    expect(await screen.findByText('“Brown” is saved.')).toBeInTheDocument();
  });

  it('switches an item off and on, and shows a refusal as it comes', async () => {
    const u = userEvent.setup();
    show(<PicklistItemsScreen type="EyeColor" />);
    await u.click(await screen.findByRole('button', { name: 'Switch off BRO eyes' }));
    await waitFor(() => expect(mock.active).toHaveBeenCalledWith('id-BRO', false));
    expect(await screen.findByText(/“BRO eyes” is switched off/)).toBeInTheDocument();

    mock.active.mockRejectedValue(
      new ApiProblem(404, { status: 404, code: 'not-found', title: 'Not found', detail: 'Picklist item not found.' }),
    );
    await u.click(screen.getByRole('button', { name: 'Switch on MAR eyes' }));
    await waitFor(() => expect(mock.active).toHaveBeenCalledWith('id-MAR', true));
    expect(await screen.findByRole('alert')).toHaveTextContent('Picklist item not found.');
  });

  it('reads the list again after a change, and keeps the focus on the control pressed', async () => {
    const u = userEvent.setup();
    show(<PicklistItemsScreen type="EyeColor" />);
    const off = await screen.findByRole('button', { name: 'Switch off BRO eyes' });
    expect(mock.items).toHaveBeenCalledTimes(1);
    await u.click(off);
    await waitFor(() => expect(mock.items).toHaveBeenCalledTimes(2));
    expect(mock.setting).toHaveBeenCalledTimes(2);
    await screen.findByText(/“BRO eyes” is switched off/);
    expect(screen.getByRole('button', { name: 'Switch off BRO eyes' })).toHaveFocus();
  });

  it('offers no Switch off for an item the server keeps always on, and says so in words', async () => {
    mock.items.mockResolvedValue([
      item('STO', 1, { label: 'Stolen', cannotBeSwitchedOff: true }),
      item('FND', 2, { label: 'Found' }),
    ]);
    show(<PicklistItemsScreen type="EyeColor" />);
    const rows = within(await screen.findByRole('grid', { name: 'Items' }))
      .getAllByRole('row')
      .slice(1);
    expect(rows[0]).toHaveTextContent('Always on');
    expect(within(rows[0] as HTMLElement).queryByRole('button', { name: /Switch off/ })).toBeNull();
    expect(within(rows[0] as HTMLElement).getByRole('button', { name: 'Change Stolen' })).toBeInTheDocument();
    expect(within(rows[1] as HTMLElement).getByRole('button', { name: 'Switch off Found' })).toBeInTheDocument();
  });

  it('keeps the focus in the row when an always-on item that was off is switched on and loses its switch', async () => {
    const u = userEvent.setup();
    mock.items.mockResolvedValue([item('STO', 1, { label: 'Stolen', isActive: false, cannotBeSwitchedOff: true })]);
    show(<PicklistItemsScreen type="EyeColor" />);
    const on = await screen.findByRole('button', { name: 'Switch on Stolen' });
    mock.items.mockResolvedValue([item('STO', 1, { label: 'Stolen', cannotBeSwitchedOff: true })]);
    await u.click(on);
    await screen.findByText(/“Stolen” is switched on/);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Change Stolen' })).toHaveFocus());
    expect(screen.queryByRole('button', { name: /Switch (on|off) Stolen/ })).toBeNull();
  });

  it('opens Add item with the New hotkey', async () => {
    const u = userEvent.setup();
    show(<PicklistItemsScreen type="EyeColor" />);
    await screen.findByRole('grid', { name: 'Items' });
    await u.keyboard('{Alt>}n{/Alt}');
    expect(await screen.findByRole('dialog', { name: 'Add an item to Eye Color' })).toBeInTheDocument();
  });

  it('shows a refused NCIC load as it comes, with nothing reported as loaded', async () => {
    const u = userEvent.setup();
    mock.ncic.mockRejectedValue(
      new ApiProblem(403, {
        status: 403,
        code: 'forbidden',
        title: 'Forbidden',
        detail: 'Your role cannot load code tables.',
      }),
    );
    show(<PicklistItemsScreen type="EyeColor" />);
    await u.click(await screen.findByRole('button', { name: 'Load NCIC codes' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Your role cannot load code tables.');
    expect(screen.queryByText(/codes added/)).toBeNull();
  });

  it('makes a value required, and optional again', async () => {
    const u = userEvent.setup();
    show(<PicklistItemsScreen type="EyeColor" />);
    const required = await screen.findByRole('checkbox', { name: 'Required on the record pages' });
    expect(required).not.toBeChecked();
    await u.click(required);
    await waitFor(() => expect(mock.required).toHaveBeenCalledWith('EyeColor', true));
    expect(
      await screen.findByText('A value from Eye Color is now required on the record pages that use it.'),
    ).toBeInTheDocument();
  });

  it('offers the NCIC load only to admin.code-tables, and reports what it added and what the table lacks', async () => {
    const u = userEvent.setup();
    const notInTable = Array.from({ length: notInTableShown + 2 }, (_, k) => ({
      value: `X${k}`,
      label: `Local ${k}`,
      isActive: k > 0,
    }));
    mock.ncic.mockResolvedValue({ added: 9, alreadyPresent: 3, notInTable } satisfies NcicImportResult);
    show(<PicklistItemsScreen type="EyeColor" />);
    const panel = await screen.findByRole('region', { name: 'NCIC code table' });
    expect(panel).toHaveTextContent('The NCIC EYE table (Eye colour) holds 12 codes');
    await u.click(within(panel).getByRole('button', { name: 'Load NCIC codes' }));
    await waitFor(() => expect(mock.ncic).toHaveBeenCalledWith('EyeColor'));
    const result = await within(panel).findByText(/9 codes added\. 3 were already in the list/);
    expect(result).toBeInTheDocument();
    expect(panel).toHaveTextContent('22 items in this list have codes that the NCIC table does not');
    expect(panel).toHaveTextContent('X0 Local 0 (switched off)');
    expect(panel).toHaveTextContent('and 2 more');
  });

  it('shows the NCIC table without the load to a holder of admin.picklists alone, and no table where there is none', async () => {
    mock.permissions = ['admin.picklists', 'picklist.read'];
    const view = show(<PicklistItemsScreen type="EyeColor" />);
    const panel = await screen.findByRole('region', { name: 'NCIC code table' });
    expect(within(panel).queryByRole('button', { name: 'Load NCIC codes' })).toBeNull();
    view.unmount();
    show(<PicklistItemsScreen type="Race" />);
    await screen.findByRole('heading', { level: 1, name: 'Race' });
    expect(screen.queryByRole('region', { name: 'NCIC code table' })).toBeNull();
  });

  it('adds the default items the list lacks, names them, and moves the focus to the items when the offer goes', async () => {
    const u = userEvent.setup();
    const missing = [
      { value: 'WarrantOtherAgency', label: 'Warrant from another agency' },
      { value: 'TurnedSelfIn', label: 'Turned self in' },
    ];
    mock.lists.mockResolvedValue([list('ArrestType', { displayName: 'Arrest Type', missingDefaults: missing })]);
    mock.defaults.mockImplementation(() => {
      mock.lists.mockResolvedValue([list('ArrestType', { displayName: 'Arrest Type' })]);
      return Promise.resolve({ added: missing });
    });
    const { container } = show(<PicklistItemsScreen type="ArrestType" />);
    const panel = await screen.findByRole('region', { name: 'Default items this list does not have' });
    expect(
      within(panel)
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual(['Warrant from another agency WarrantOtherAgency', 'Turned self in TurnedSelfIn']);
    expect(panel).toHaveTextContent('Arrest types in NIBRS');
    expect((await axe(container)).violations).toEqual([]);

    await u.click(within(panel).getByRole('button', { name: 'Add these items' }));
    expect(
      await screen.findByText('Added to Arrest Type: Warrant from another agency, Turned self in.'),
    ).toBeInTheDocument();
    expect(mock.defaults).toHaveBeenCalledExactlyOnceWith('ArrestType');
    expect(screen.queryByRole('region', { name: 'Default items this list does not have' })).toBeNull();
    await waitFor(() => expect(screen.getByRole('heading', { level: 2, name: 'Items' })).toHaveFocus());
  });

  it('says when there was nothing left to add, and shows a refusal as it comes, keeping the focus in the page', async () => {
    const u = userEvent.setup();
    mock.lists.mockResolvedValue([
      list('ArrestType', { missingDefaults: [{ value: 'TurnedSelfIn', label: 'Turned self in' }] }),
    ]);
    mock.defaults.mockResolvedValueOnce({ added: [] }).mockRejectedValueOnce(
      new ApiProblem(422, {
        status: 422,
        code: 'picklist.region-locked',
        title: 'Refused',
        detail: 'Your region has locked the Arrest Type list.',
      }),
    );
    show(<PicklistItemsScreen type="ArrestType" />);
    await u.click(await screen.findByRole('button', { name: 'Add these items' }));
    expect(
      await screen.findByText('Nothing was added: ArrestType has no default items left to add.'),
    ).toBeInTheDocument();
    // The region has locked the list since: the offer goes, and the focus moves to the items.
    mock.lists.mockResolvedValue([list('ArrestType', { fromRegion: true, regionLocked: true })]);
    mock.region.mockResolvedValue({ published: true, locked: true, items: [] } satisfies PicklistRegion);
    await u.click(screen.getByRole('button', { name: 'Add these items' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Your region has locked the Arrest Type list.');
    await waitFor(() => expect(screen.getByRole('heading', { level: 2, name: 'Items' })).toHaveFocus());
  });

  it('offers the default items only to who may change the list', async () => {
    const missingDefaults = [{ value: 'TurnedSelfIn', label: 'Turned self in' }];
    mock.lists.mockResolvedValue([list('ArrestType', { missingDefaults, fromRegion: true, regionLocked: true })]);
    mock.region.mockResolvedValue({ published: true, locked: true, items: [] } satisfies PicklistRegion);
    const locked = show(<PicklistItemsScreen type="ArrestType" />);
    await screen.findByRole('grid', { name: 'Items' });
    expect(screen.queryByRole('button', { name: 'Add these items' })).toBeNull();
    locked.unmount();

    mock.permissions = ['picklist.read'];
    mock.lists.mockResolvedValue([list('ArrestType', { missingDefaults })]);
    show(<PicklistItemsScreen type="ArrestType" />);
    await screen.findByRole('grid', { name: 'Items' });
    expect(screen.queryByRole('button', { name: 'Add these items' })).toBeNull();
  });

  it('filters a long list and shows at most two hundred rows', async () => {
    const u = userEvent.setup();
    mock.items.mockResolvedValue(Array.from({ length: 250 }, (_, k) => item(`C${String(k).padStart(3, '0')}`, k)));
    show(<PicklistItemsScreen type="EyeColor" />);
    expect(
      await screen.findByText('Showing the first 200 of 250 items. Type a code or part of a label to narrow the list.'),
    ).toBeInTheDocument();
    expect(within(screen.getByRole('grid', { name: 'Items' })).getAllByRole('row')).toHaveLength(201);
    await u.type(screen.getByRole('searchbox', { name: /^Find an item/ }), 'c24');
    expect(await screen.findByText('10 of 250 items.')).toBeInTheDocument();
  });
});
