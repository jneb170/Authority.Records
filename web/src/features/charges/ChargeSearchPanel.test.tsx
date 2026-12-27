// What the agency sets for finding a charge (post-MVP item 11), mounted with the API replaced: the supplied shorthand
// beside the agency's own, each line's source and what it finds said in words; a supplied line switched off, changed and
// put back; the agency's own added, changed and removed, with the editor's checks and the server's refusal on its
// field; the charges moved up put in order, taken off and added through the charge picker; nothing to change for a
// reader without admin.charges; and no supplied list, state code or Texas statute for an agency of another state.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { ChargeSearchList, ChargeShorthand, MovedUpCharge } from './api';
import { charge } from './chargeTestData';

const mock = vi.hoisted(() => ({
  list: vi.fn(),
  add: vi.fn(),
  save: vi.fn(),
  moveUp: vi.fn(),
  order: vi.fn(),
  remove: vi.fn(),
  search: vi.fn(),
}));

vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  chargeSearchListQuery: { queryKey: ['charges', 'admin', 'search-list'], queryFn: () => mock.list() as unknown },
  addShorthand: (...args: unknown[]) => mock.add(...args) as unknown,
  saveShorthand: (...args: unknown[]) => mock.save(...args) as unknown,
  moveChargeUp: (...args: unknown[]) => mock.moveUp(...args) as unknown,
  orderMovedUp: (...args: unknown[]) => mock.order(...args) as unknown,
  removeSearchLine: (...args: unknown[]) => mock.remove(...args) as unknown,
}));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  chargeSearchQuery: (q: string) => ({ queryKey: ['charges', 'search', q], queryFn: () => mock.search(q) as unknown }),
}));

const { ChargeSearchPanel, findsOf } = await import('./ChargeSearchPanel');

const line = (over: Partial<ChargeShorthand>): ChargeShorthand => ({
  entryId: null,
  words: 'BMV',
  finds: ['22990011', 'PC 30.04'],
  isEnabled: true,
  source: 'supplied',
  suppliedFinds: ['22990011', 'PC 30.04'],
  chargesFound: 4,
  firstFound: 'Burglary of a vehicle',
  ...over,
});

const texasList: ChargeSearchList = {
  hasSuppliedList: true,
  takesStateCodes: true,
  shorthands: [
    line({}),
    line({ words: 'PI', finds: ['PC 49.02'], suppliedFinds: ['PC 49.02'], chargesFound: 0, firstFound: null }),
    // Switched off by a line of the agency's that says nothing else.
    line({ entryId: 'off', words: 'DWI', finds: [], isEnabled: false, source: 'changed', suppliedFinds: ['54040009'] }),
    line({
      entryId: 'changed',
      words: 'POM',
      finds: ['HSC 481.121(b)(1)'],
      source: 'changed',
      suppliedFinds: ['HSC 481.121'],
      chargesFound: 1,
      firstFound: 'Possession of marijuana, 2 oz or less',
    }),
    line({
      entryId: 'own',
      words: 'Wreck',
      finds: ['TRC 550.022'],
      source: 'own',
      suppliedFinds: null,
      chargesFound: 1,
      firstFound: 'Accident involving damage to vehicle',
    }),
  ],
  movedUp: [
    { entryId: 'm1', place: 1, offenseName: 'Loud music', statute: 'LG Ord. 12-3', stateCode: null, chargeId: 'c1' },
    {
      entryId: 'm2',
      place: 2,
      offenseName: 'BURGLARY OF VEHICLE',
      statute: 'PC 30.04(d)(2)(A)',
      stateCode: '22990011',
      chargeId: 'c2',
    },
    { entryId: 'm3', place: 3, offenseName: 'Old ordinance', statute: null, stateCode: null, chargeId: null },
  ],
};

function show(canManage = true) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ChargeSearchPanel canManage={canManage} />
    </QueryClientProvider>,
  );
}

const table = () => screen.findByRole('grid', { name: 'Shorthand' });
const row = async (words: string) =>
  (await within(await table()).findByRole('rowheader', { name: new RegExp(`^${words}`) })).closest(
    '[role="row"]',
  ) as HTMLElement;
const press = async (name: string | RegExp) => userEvent.click(await screen.findByRole('button', { name }));

beforeEach(() => {
  mock.list.mockReset().mockResolvedValue(texasList);
  mock.add.mockReset().mockResolvedValue({ id: 'new' });
  mock.save.mockReset().mockResolvedValue(undefined);
  mock.moveUp.mockReset().mockResolvedValue({ id: 'new' });
  mock.order.mockReset().mockResolvedValue(undefined);
  mock.remove.mockReset().mockResolvedValue(undefined);
  mock.search.mockReset().mockResolvedValue([]);
});

describe('the shorthand', () => {
  it('says each line’s source and what it finds in words, with nothing to change for a reader, and passes axe', async () => {
    const { container } = show(false);
    expect(await row('BMV')).toHaveTextContent('22990011, PC 30.04');
    expect(await row('BMV')).toHaveTextContent('Burglary of a vehicle and 3 more');
    expect(await row('BMV')).toHaveTextContent('Supplied');
    expect(await row('PI')).toHaveTextContent('Finds no charge');
    // Switched off: it says so, and still shows what the supplied one would find.
    expect(await row('DWI')).toHaveTextContent(/^DWIOff.*54040009/);
    expect(await row('POM')).toHaveTextContent('Changed by the agency');
    expect(await row('POM')).toHaveTextContent('Possession of marijuana, 2 oz or less');
    expect(await row('Wreck')).toHaveTextContent('Agency’s own');
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.queryByRole('combobox')).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('switches a supplied line off with a line of the agency’s, and on again by taking that line away', async () => {
    show();
    await press('Switch off BMV');
    await waitFor(() => expect(mock.add).toHaveBeenCalledWith('BMV', [], false));
    expect(await screen.findByText(/“BMV” is switched off/)).toBeInTheDocument();

    await press('Switch on DWI');
    await waitFor(() => expect(mock.remove).toHaveBeenCalledWith('off'));
  });

  it('switches the agency’s own line off and keeps what it finds; removes it; puts a changed one back', async () => {
    show();
    await press('Switch off Wreck');
    await waitFor(() => expect(mock.save).toHaveBeenCalledWith('own', ['TRC 550.022'], false));
    await press('Remove Wreck');
    await waitFor(() => expect(mock.remove).toHaveBeenCalledWith('own'));
    await press('Use the supplied one for POM');
    await waitFor(() => expect(mock.remove).toHaveBeenCalledWith('changed'));
    // Only the agency's own is removed; a supplied line has no such button.
    expect(screen.queryByRole('button', { name: 'Remove BMV' })).toBeNull();
    expect(screen.queryByRole('button', { name: /Use the supplied one for BMV/ })).toBeNull();
  });

  it('adds a shorthand after its own checks, and shows the server’s refusal on the field', async () => {
    const u = userEvent.setup();
    show();
    await press('Add shorthand');
    const dialog = await screen.findByRole('dialog', { name: 'Add a shorthand' });
    await u.click(within(dialog).getByRole('button', { name: 'Add' }));
    expect(within(dialog).getByText('Enter the words officers type.')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter what the words find.')).toBeInTheDocument();
    expect(mock.add).not.toHaveBeenCalled();

    await u.type(within(dialog).getByRole('textbox', { name: /^Officers type/ }), ' Hit and run ');
    await u.type(within(dialog).getByRole('textbox', { name: /^It finds/ }), 'TRC 550.022{enter}burglary of a vehicle');
    mock.add.mockRejectedValueOnce(
      new ApiProblem(400, {
        title: 'Validation failed',
        code: 'validation',
        errors: {
          Finds: [
            '"burglary of a vehicle" is not a statute code and its section, or a code from the state\'s charge list.',
          ],
        },
      }),
    );
    await u.click(within(dialog).getByRole('button', { name: 'Add' }));
    await waitFor(() =>
      expect(mock.add).toHaveBeenCalledWith('Hit and run', ['TRC 550.022', 'burglary of a vehicle'], true),
    );
    expect(await within(dialog).findByText(/is not a statute code and its section/)).toBeInTheDocument();

    await u.clear(within(dialog).getByRole('textbox', { name: /^It finds/ }));
    await u.type(within(dialog).getByRole('textbox', { name: /^It finds/ }), 'TRC 550.022, TRC 550.024');
    await u.click(within(dialog).getByRole('button', { name: 'Add' }));
    await waitFor(() => expect(mock.add).toHaveBeenLastCalledWith('Hit and run', ['TRC 550.022', 'TRC 550.024'], true));
    expect(await screen.findByText('“Hit and run” is added.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('changes a supplied line by a line of the agency’s with the same words, and the agency’s own in place', async () => {
    const u = userEvent.setup();
    show();
    await press('Change BMV');
    let dialog = await screen.findByRole('dialog', { name: 'Change what “BMV” finds' });
    // The words stay; the box starts from what the supplied one finds.
    expect(within(dialog).queryByRole('textbox', { name: /^Officers type/ })).toBeNull();
    const finds = within(dialog).getByRole('textbox', { name: /^It finds/ });
    expect(finds).toHaveValue('22990011\nPC 30.04');
    await u.clear(finds);
    await u.type(finds, 'PC 30.04');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.add).toHaveBeenCalledWith('BMV', ['PC 30.04'], true));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());

    await press('Change Wreck');
    dialog = await screen.findByRole('dialog', { name: 'Change what “Wreck” finds' });
    await u.type(within(dialog).getByRole('textbox', { name: /^It finds/ }), '{enter}TRC 550.024');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.save).toHaveBeenCalledWith('own', ['TRC 550.022', 'TRC 550.024'], true));
  });

  it('changes what a switched-off line finds and leaves it off, saying so', async () => {
    const u = userEvent.setup();
    show();
    await press('Change DWI');
    const dialog = await screen.findByRole('dialog', { name: 'Change what “DWI” finds' });
    expect(within(dialog).getByRole('textbox', { name: /^It finds/ })).toHaveValue('54040009');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.save).toHaveBeenCalledWith('off', ['54040009'], false));
    expect(await screen.findByText('“DWI” is saved. It is still switched off.')).toBeInTheDocument();
  });

  it('keeps the keyboard on the line: a supplied one switched off is the same line, a removed one gives the heading', async () => {
    show();
    mock.add.mockImplementation(() => {
      const shorthands = texasList.shorthands.map((s) =>
        s.words === 'BMV' ? { ...s, entryId: 'new', finds: [], isEnabled: false, source: 'changed' } : s,
      );
      mock.list.mockResolvedValue({ ...texasList, shorthands });
      return Promise.resolve({ id: 'new' });
    });
    await press('Switch off BMV');
    const back = await screen.findByRole('button', { name: 'Switch on BMV' });
    await waitFor(() => expect(back).toHaveFocus());

    mock.remove.mockImplementation(() => {
      mock.list.mockResolvedValue({
        ...texasList,
        shorthands: texasList.shorthands.filter((s) => s.words !== 'Wreck'),
      });
      return Promise.resolve();
    });
    await press('Remove Wreck');
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Remove Wreck' })).toBeNull());
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Shorthand' })).toHaveFocus());
  });

  it('keeps the keyboard on its own line where two lines differ only by a hyphen', async () => {
    const twins = (off: boolean) => ({
      ...texasList,
      shorthands: [
        line({ words: 'hit and run' }),
        line({ entryId: 'own', words: 'hit-and-run', source: 'own', suppliedFinds: null, isEnabled: !off }),
      ],
    });
    mock.list.mockResolvedValue(twins(false));
    show();
    mock.save.mockImplementation(() => {
      mock.list.mockResolvedValue(twins(true));
      return Promise.resolve();
    });
    await press('Switch off hit-and-run');
    const back = await screen.findByRole('button', { name: 'Switch on hit-and-run' });
    await waitFor(() => expect(back).toHaveFocus());
    const ids = screen.getAllByRole('button', { name: /^(Change|Switch)/ }).map((b) => b.id);
    expect(new Set(ids).size).toBe(ids.length);
  });

  it('reads what is typed in the box one on a line, commas and semicolons too', () => {
    expect(findsOf(' PC 30.04 \n\n22990011, HSC 481.121; TRC 550.022\n')).toEqual([
      'PC 30.04',
      '22990011',
      'HSC 481.121',
      'TRC 550.022',
    ]);
  });
});

describe('the charges moved up', () => {
  const list = () => screen.findByRole('list', { name: 'Charges moved up' });

  it('lists them in order, each by name with its statute and code, and says when the catalog no longer has one', async () => {
    show(false);
    const items = within(await list()).getAllByRole('listitem');
    expect(items.map((i) => i.textContent)).toEqual([
      'Loud musicLG Ord. 12-3',
      'BURGLARY OF VEHICLEPC 30.04(d)(2)(A) · Code 22990011',
      'Old ordinanceSwitched off, or no longer in the catalog',
    ]);
  });

  it('moves one up or down by sending the whole order, and takes one off', async () => {
    show();
    await list();
    expect(screen.getByRole('button', { name: 'Up Loud music' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Down Old ordinance' })).toBeDisabled();
    await press('Up BURGLARY OF VEHICLE');
    await waitFor(() => expect(mock.order).toHaveBeenCalledWith(['m2', 'm1', 'm3']));
    await press('Down BURGLARY OF VEHICLE');
    await waitFor(() => expect(mock.order).toHaveBeenLastCalledWith(['m1', 'm3', 'm2']));
    await press('Take off Old ordinance');
    await waitFor(() => expect(mock.remove).toHaveBeenCalledWith('m3'));
  });

  it('keeps the keyboard in the list: the other button at its end, the next charge when one is taken off', async () => {
    const [m1, m2, m3] = texasList.movedUp as [MovedUpCharge, MovedUpCharge, MovedUpCharge];
    show();
    await list();
    mock.order.mockImplementation(() => {
      mock.list.mockResolvedValue({ ...texasList, movedUp: [m2, m1, m3] });
      return Promise.resolve();
    });
    await press('Up BURGLARY OF VEHICLE');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Up BURGLARY OF VEHICLE' })).toBeDisabled());
    await waitFor(() => expect(screen.getByRole('button', { name: 'Down BURGLARY OF VEHICLE' })).toHaveFocus());

    mock.remove.mockImplementation((id: string) => {
      mock.list.mockResolvedValue({ ...texasList, movedUp: id === 'm2' ? [m1, m3] : [] });
      return Promise.resolve();
    });
    await press('Take off BURGLARY OF VEHICLE');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Take off Loud music' })).toHaveFocus());
    mock.remove.mockImplementation(() => {
      mock.list.mockResolvedValue({ ...texasList, movedUp: [] });
      return Promise.resolve();
    });
    await press('Take off Loud music');
    await screen.findByText('No charge is moved up.');
    // The next line went meanwhile too (somebody else's change), so the panel's heading takes the focus.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'How officers find a charge' })).toHaveFocus());
  });

  it('moves up the charge chosen in the picker, and not one already moved up', async () => {
    const u = userEvent.setup();
    mock.search.mockResolvedValue([charge({ id: 'c1' }), charge({ id: 'c9', offenseName: 'Zebra at large' })]);
    show();
    await u.type(await screen.findByRole('combobox', { name: /^Move a charge up/ }), 'la');
    expect(await screen.findByRole('option', { name: /^Loud music/ })).toHaveTextContent('Already added');
    await u.click(screen.getByRole('option', { name: /^Zebra at large/ }));
    await waitFor(() => expect(mock.moveUp).toHaveBeenCalledWith('c9'));
    expect(await screen.findByText('“Zebra at large” is moved up.')).toBeInTheDocument();
  });
});

describe('an agency of a state with no supplied list', () => {
  it('starts with no shorthand, names no state code or Texas statute, and adds its own by statute', async () => {
    mock.list.mockResolvedValue({ hasSuppliedList: false, takesStateCodes: false, shorthands: [], movedUp: [] });
    const { container } = show();
    expect(await screen.findByText('No shorthand yet.')).toBeInTheDocument();
    expect(screen.getByText('No charge is moved up.')).toBeInTheDocument();
    expect(screen.getByText(/then the rest by name/)).toBeInTheDocument();
    expect(container).not.toHaveTextContent(/supplied|DPS|Texas/i);

    await press('Add shorthand');
    const dialog = await screen.findByRole('dialog', { name: 'Add a shorthand' });
    expect(within(dialog).getByRole('textbox', { name: /^It finds/ })).not.toHaveAttribute('placeholder');
    // The help, which a screen reader reads with the box, names only a statute.
    expect(dialog).toHaveTextContent(/a statute code and section, as the charges cite it/);
    expect(dialog).not.toHaveTextContent(/PC 30\.04|state’s code|DPS/);
  });
});
