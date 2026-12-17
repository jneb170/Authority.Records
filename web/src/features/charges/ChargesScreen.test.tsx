// The Charges screen (classic retirement B5b) mounted with the API replaced: the catalog as a Supervisor browses it (no
// change offered) and as an Admin keeps it; another state's rows marked and the warning about them; Add and Change with
// the levels of the row's state, the editor's checks and the server's refusals on their fields; Switch off and on; Delete
// behind a question; the DPS imports only for a Texas agency's administrator, and what each reports.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import { charge, oklahoma, texas } from './chargeTestData';

const mock = vi.hoisted(() => ({
  states: vi.fn(),
  catalog: vi.fn(),
  add: vi.fn(),
  save: vi.fn(),
  active: vi.fn(),
  remove: vi.fn(),
  codes: vi.fn(),
  mapping: vi.fn(),
  permissions: [] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'u', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: { timeZoneId: 'America/Chicago', hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' } },
    error: null,
  }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  chargeStatesQuery: { queryKey: ['charges', 'admin', 'states'], queryFn: () => mock.states() as unknown },
  chargeCatalogQuery: (search: unknown) => ({
    queryKey: ['charges', 'admin', 'catalog', search],
    queryFn: () => mock.catalog(search) as unknown,
  }),
  addCharge: (...args: unknown[]) => mock.add(...args) as unknown,
  saveCharge: (...args: unknown[]) => mock.save(...args) as unknown,
  setChargeActive: (...args: unknown[]) => mock.active(...args) as unknown,
  deleteCharge: (...args: unknown[]) => mock.remove(...args) as unknown,
  importOffenseCodes: (...args: unknown[]) => mock.codes(...args) as unknown,
  importNibrsMapping: (...args: unknown[]) => mock.mapping(...args) as unknown,
}));

const { ChargesScreen } = await import('./ChargesScreen');

const rows = [
  charge(),
  charge({
    id: 'dps',
    offenseName: 'Burglary of habitation',
    isAgencyDefined: false,
    dpsOffenseCode: '22990004',
    dpsListVersion: 20,
    effectiveFrom: '2025-09-01',
    statuteCode: 'PC',
    statuteCitation: '30.02(c)(2)',
    offenseLevel: 2,
    levelLabel: 'Felony, 2nd degree',
    nibrsLabel: '220',
    nibrsMappingKind: 0,
  }),
  charge({
    id: 'ok',
    offenseName: 'Reckless driving',
    state: 'OK',
    offenseLevel: 9,
    levelLabel: 'Misdemeanor, class per statute',
    isActive: false,
  }),
];

const admin = ['admin.charges', 'charge.read', 'charge.seed'];
const supervisor = ['charge.read', 'charge.seed'];

function show(ui: ReactNode = <ChargesScreen />) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{ui}</QueryClientProvider>);
}

const table = () => screen.findByRole('grid', { name: 'Charges' });
const row = async (name: string) =>
  (await within(await table()).findByRole('rowheader', { name: new RegExp(`^${name}`) })).closest(
    '[role="row"]',
  ) as HTMLElement;

beforeEach(() => {
  mock.permissions = admin;
  mock.states.mockReset().mockResolvedValue(texas);
  mock.catalog.mockReset().mockResolvedValue(rows);
  mock.add.mockReset().mockResolvedValue({ id: 'new' });
  mock.save.mockReset().mockResolvedValue(undefined);
  mock.active.mockReset().mockResolvedValue(undefined);
  mock.remove.mockReset().mockResolvedValue(undefined);
  mock.codes.mockReset();
  mock.mapping.mockReset();
});

describe('the catalog', () => {
  it('lets a Supervisor browse every row, inactive ones and another state’s included, with nothing to change, and passes axe', async () => {
    mock.permissions = supervisor;
    const { container } = show();
    await table();
    expect(mock.catalog).toHaveBeenCalledWith({ q: '', includeInactive: true, includeHistorical: false });
    expect(screen.getByText(/Only administrators can change it/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Add charge/ })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Import DPS files' })).toBeNull();
    expect(screen.queryByRole('button', { name: /^Switch/ })).toBeNull();
    // The DPS row keeps its code, statute as stored and source; the Oklahoma row is marked, and the warning says why.
    const dps = await row('Burglary of habitation');
    expect(dps).toHaveTextContent('22990004');
    expect(dps).toHaveTextContent('PC 30.02(c)(2)');
    expect(dps).toHaveTextContent('DPS v20, from 2025-09-01');
    expect(await row('Reckless driving')).toHaveTextContent('Oklahoma law');
    // A switched-off row says so in words beside its name.
    expect(await row('Reckless driving')).toHaveTextContent(/^Reckless drivingOff/);
    expect(await row('Loud music')).not.toHaveTextContent('Off');
    expect(screen.getByText(/follow Oklahoma law, not Texas law/)).toBeInTheDocument();
    expect(screen.getByText('3 charges.')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('searches as typed, and offers the superseded rows only in Texas', async () => {
    const u = userEvent.setup();
    show();
    await table();
    await u.type(screen.getByRole('searchbox', { name: /^Find a charge/ }), 'burglary');
    await waitFor(() =>
      expect(mock.catalog).toHaveBeenLastCalledWith({ q: 'burglary', includeInactive: true, includeHistorical: false }),
    );
    await u.click(screen.getByRole('checkbox', { name: /Include superseded DPS rows/ }));
    await u.click(screen.getByRole('checkbox', { name: 'Include inactive' }));
    await waitFor(() =>
      expect(mock.catalog).toHaveBeenLastCalledWith({ q: 'burglary', includeInactive: false, includeHistorical: true }),
    );
  });

  it('gives an agency outside Texas no DPS import, codes or superseded rows', async () => {
    mock.states.mockResolvedValue(oklahoma);
    mock.catalog.mockResolvedValue([charge({ state: 'OK', offenseLevel: 9 })]);
    show();
    await table();
    expect(screen.queryByRole('button', { name: 'Import DPS files' })).toBeNull();
    expect(screen.queryByRole('checkbox', { name: /superseded/ })).toBeNull();
    expect(screen.queryByRole('columnheader', { name: 'DPS code' })).toBeNull();
    expect(screen.queryByText(/another state’s law/)).toBeNull();
  });

  it('says when the server caps the list', async () => {
    mock.catalog.mockResolvedValue(
      Array.from({ length: 100 }, (_, i) => charge({ id: `c${i}`, offenseName: `Row ${i}` })),
    );
    show();
    expect(await screen.findByText(/Showing the first 100 matches/)).toBeInTheDocument();
  });

  it('shows a refused read of the list as it comes, and still offers an administrator Add charge and the imports', async () => {
    // An agency's own role may hold admin.charges without charge.read: the list is refused, the changes are not.
    mock.permissions = ['admin.charges', 'config.read'];
    mock.catalog.mockRejectedValue(
      new ApiProblem(403, {
        status: 403,
        code: 'forbidden',
        title: 'Forbidden',
        detail: 'Your role cannot read charges.',
      }),
    );
    show();
    expect(await screen.findByRole('alert')).toHaveTextContent('Your role cannot read charges.');
    expect(screen.getByRole('button', { name: /Add charge/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Import DPS files' })).toBeInTheDocument();
  });

  it('shows a refused read of the states as it comes', async () => {
    mock.states.mockRejectedValue(
      new ApiProblem(403, {
        status: 403,
        code: 'forbidden',
        title: 'Forbidden',
        detail: 'Your role cannot read charges.',
      }),
    );
    show();
    expect(await screen.findByRole('alert')).toHaveTextContent('Your role cannot read charges.');
  });
});

describe('changing the catalog', () => {
  it('adds a charge under the agency’s state, after its own checks', async () => {
    const u = userEvent.setup();
    show();
    await table();
    await u.click(screen.getByRole('button', { name: /Add charge/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a charge' });
    await u.click(within(dialog).getByRole('button', { name: 'Add' }));
    expect(await within(dialog).findByText('Enter the offense name.')).toBeInTheDocument();
    expect(within(dialog).getByText('Choose the level / degree.')).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /^Offense name/ })).toHaveFocus();
    expect(mock.add).not.toHaveBeenCalled();

    await u.type(within(dialog).getByRole('textbox', { name: /^Offense name/ }), 'Loud music');
    await u.click(within(dialog).getByRole('button', { name: /Level \/ degree/ }));
    expect(await screen.findAllByRole('option')).toHaveLength(10);
    await u.click(screen.getByRole('option', { name: 'Class C misdemeanor' }));
    await u.click(within(dialog).getByRole('checkbox', { name: /Citation eligible/ }));
    await u.click(within(dialog).getByRole('button', { name: 'Add' }));

    await waitFor(() => expect(mock.add).toHaveBeenCalledTimes(1));
    expect(mock.add.mock.calls[0]?.[0]).toMatchObject({
      offenseName: 'Loud music',
      offenseLevel: 8,
      isCitationEligible: true,
      isActive: true,
      ucrCode: '',
      statuteCode: null,
    });
    expect(await screen.findByText('“Loud music” is added to the catalog.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('changes another state’s row with only its levels, and puts the server’s refusal on its field', async () => {
    mock.save.mockRejectedValue(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        title: 'Validation',
        errors: { UcrCode: ['Not a NIBRS offense code.'] },
      }),
    );
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Reckless driving')).getByRole('button', { name: 'Change Reckless driving' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change “Reckless driving”' });
    expect(dialog).toHaveTextContent('This row follows Oklahoma law');
    await u.click(within(dialog).getByRole('button', { name: /Level \/ degree/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Felony, degree per statute',
      'Misdemeanor, class per statute',
    ]);
    await u.keyboard('{Escape}');
    await u.type(within(dialog).getByRole('textbox', { name: /^NIBRS \(UCR\) code/ }), '99Z');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(mock.save).toHaveBeenCalledTimes(1));
    expect(mock.save.mock.calls[0]).toEqual([
      'ok',
      expect.objectContaining({ offenseLevel: 9, ucrCode: '99Z', isActive: false }),
    ]);
    const ucr = within(dialog).getByRole('textbox', { name: /^NIBRS \(UCR\) code/ });
    expect(await within(dialog).findByText('Not a NIBRS offense code.')).toBeInTheDocument();
    await waitFor(() => expect(ucr).toHaveFocus());
  });

  it('offers no Change or Delete for a row imported from the DPS list, only its switch', async () => {
    show();
    const dps = await row('Burglary of habitation');
    expect(within(dps).queryByRole('button', { name: /^Change/ })).toBeNull();
    expect(within(dps).queryByRole('button', { name: /^Delete/ })).toBeNull();
    expect(within(dps).getByRole('button', { name: 'Switch off Burglary of habitation' })).toBeInTheDocument();
  });

  it('switches a row off and on', async () => {
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Loud music')).getByRole('button', { name: 'Switch off Loud music' }));
    await waitFor(() => expect(mock.active).toHaveBeenCalledWith('c1', false));
    expect(await screen.findByText(/“Loud music” is switched off/)).toBeInTheDocument();
    await u.click(within(await row('Reckless driving')).getByRole('button', { name: 'Switch on Reckless driving' }));
    await waitFor(() => expect(mock.active).toHaveBeenCalledWith('ok', true));
  });

  it('deletes an agency row only after the question, and shows the server’s refusal', async () => {
    mock.remove.mockRejectedValue(
      new ApiProblem(422, {
        status: 422,
        code: 'rule',
        title: 'Not allowed',
        detail: 'The charge is linked to records: switch it off instead.',
      }),
    );
    const u = userEvent.setup();
    show();
    await u.click(within(await row('Loud music')).getByRole('button', { name: 'Delete Loud music' }));
    const question = await screen.findByRole('alertdialog', { name: 'Delete “Loud music”?' });
    await u.click(within(question).getByRole('button', { name: 'Cancel' }));
    expect(mock.remove).not.toHaveBeenCalled();

    await u.click(within(await row('Loud music')).getByRole('button', { name: 'Delete Loud music' }));
    await u.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(mock.remove).toHaveBeenCalledWith('c1'));
    expect(await screen.findByText(/linked to records: switch it off instead/)).toBeInTheDocument();
  });
});

describe('the DPS imports', () => {
  it('imports the offense code list with its date and reports the rows not applied', async () => {
    mock.codes.mockResolvedValue({
      version: 20,
      effectiveFrom: '2025-09-01',
      rowsRead: 3,
      added: 1,
      unchanged: 1,
      superseded: 0,
      retired: 0,
      conflicts: ['Row 4: 22990004 has no level.'],
    });
    const u = userEvent.setup();
    show();
    await table();
    await u.click(screen.getByRole('button', { name: 'Import DPS files' }));
    const panel = screen.getByRole('region', { name: 'Import the Texas DPS files' });
    const importButton = within(panel).getByRole('button', { name: 'Import' });
    expect(importButton).toBeDisabled();
    const file = new File(['xls'], 'v20offensecodes.xls', { type: 'application/vnd.ms-excel' });
    await u.upload(panel.querySelector('input[type="file"]') as HTMLInputElement, file);
    await u.type(within(panel).getByLabelText(/^Effective date/), '2025-09-01');
    await u.click(importButton);

    await waitFor(() => expect(mock.codes).toHaveBeenCalledWith(file, '2025-09-01'));
    expect(
      await within(panel).findByText(/DPS list version 20, effective 2025-09-01: 3 rows read, 1 added/),
    ).toBeInTheDocument();
    expect(within(panel).getByText('Row 4: 22990004 has no level.')).toBeInTheDocument();
  });

  it('imports the NIBRS mapping and shows a refusal as it comes', async () => {
    mock.mapping.mockRejectedValue(
      new ApiProblem(422, { status: 422, code: 'rule', title: 'Not allowed', detail: 'Texas agencies only.' }),
    );
    const u = userEvent.setup();
    show();
    await table();
    await u.click(screen.getByRole('button', { name: 'Import DPS files' }));
    const panel = screen.getByRole('region', { name: 'Import the Texas DPS files' });
    const file = new File(['xlsx'], 'txucroffensecodetable.xlsx');
    const inputs = panel.querySelectorAll('input[type="file"]');
    await u.upload(inputs[1] as HTMLInputElement, file);
    await u.click(within(panel).getByRole('button', { name: 'Import mapping' }));
    await waitFor(() => expect(mock.mapping).toHaveBeenCalledWith(file));
    expect(await within(panel).findByText(/Texas agencies only/)).toBeInTheDocument();
  });
});
