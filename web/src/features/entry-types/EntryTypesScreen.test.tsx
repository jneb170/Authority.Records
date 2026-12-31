// The Entry types page mounted with the API replaced: the list in its two groups, what the form reads from the server's patterns and
// sends, the edition every change names, where each refusal lands, a charge's state in words, and the order by keyboard. The charge
// picker has tests of its own (components/ChargePicker.test.tsx): here a button stands in for it and hands over a charge.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import { patternLabel } from '../../components/entryWords';
import { patternsWithPage } from '../incidents/entry/patterns';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { EntryPattern, EntryType, EntryTypeCharge, EntryTypeList } from './api';
import { chargeRule, codeList, filesWords, kindLabel, spelt, toRequest, draftOf } from './entryTypes';

const mock = vi.hoisted(() => ({
  list: vi.fn<() => Promise<EntryTypeList>>(),
  create: vi.fn(),
  update: vi.fn(),
  active: vi.fn(),
  order: vi.fn(),
  permissions: ['admin.picklists', 'charge.read'] as string[],
  required: [] as string[],
  settingsError: null as unknown,
  effectiveOn: undefined as string | undefined,
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'u', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () =>
    mock.settingsError
      ? { data: undefined, error: mock.settingsError }
      : { data: { incidentRequiredFields: mock.required, timeZoneId: 'America/Chicago' }, error: null },
}));
vi.mock('../../components/ChargePicker', () => ({
  ChargePicker: ({
    id,
    label,
    effectiveOn,
    onChoose,
  }: {
    id: string;
    label: string;
    effectiveOn: string | undefined;
    onChoose: (c: Record<string, unknown>) => void;
  }) => {
    mock.effectiveOn = effectiveOn;
    return (
      <button
        id={id}
        type="button"
        onClick={() =>
          onChoose({ id: 'c9', offenseName: 'ROBBERY', statuteCitation: 'PC 29.02', chargeLevel: 'F2', ucrCode: '120' })
        }
      >
        {label}
      </button>
    );
  },
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  entryTypesQuery: { queryKey: ['entry-types', 'admin'], queryFn: () => mock.list() },
  createEntryType: (...args: unknown[]) => mock.create(...args) as unknown,
  updateEntryType: (...args: unknown[]) => mock.update(...args) as unknown,
  setEntryTypeActive: (...args: unknown[]) => mock.active(...args) as unknown,
  setEntryTypeOrder: (...args: unknown[]) => mock.order(...args) as unknown,
}));

const { EntryTypesScreen } = await import('./EntryTypesScreen');

const theftPattern: EntryPattern = {
  name: 'Theft',
  group: 'Crime',
  offenseCodes: ['23A', '23B', '23C', '23D', '23E', '23F', '23G', '23H'],
  kinds: [
    { code: 'Shoplifting', offenseCode: '23C' },
    { code: 'FromBuilding', offenseCode: '23D' },
  ],
  parts: ['SuspectVehicle', 'Witness', 'Files'],
};
const burglaryPattern: EntryPattern = {
  name: 'Burglary',
  group: 'Crime',
  offenseCodes: ['220'],
  kinds: [],
  parts: ['Witness'],
};
const informationPattern: EntryPattern = {
  name: 'Information',
  group: 'NoCrime',
  offenseCodes: [],
  kinds: [],
  parts: [],
};
const patterns = [theftPattern, burglaryPattern, informationPattern];

const charge = (over: Partial<EntryTypeCharge> = {}): EntryTypeCharge => ({
  id: 'c1',
  dpsOffenseCode: '23999999',
  name: 'THEFT CLASS C',
  statute: 'Class C',
  level: 'MC',
  status: 'Offered',
  outsidePattern: false,
  ...over,
});

const type = (over: Partial<EntryType> = {}): EntryType => ({
  id: 't1',
  key: 'theft',
  name: 'Theft',
  hint: 'Shoplifting, taken from a yard or porch',
  group: 'Crime',
  sortOrder: 0,
  isActive: true,
  pattern: 'Theft',
  kind: null,
  openParts: [],
  sentencesStartNarrative: true,
  followsStateCharges: true,
  canFollowStateCharges: true,
  charges: [charge(), charge({ id: 'c2', dpsOffenseCode: '23990191', name: 'THEFT PROP >=$100<$750', level: 'MB' })],
  lastChangedUtc: '2026-12-27T12:00:00',
  edition: 4,
  ...over,
});
const burglary = type({
  id: 't2',
  key: 'burglary',
  name: 'Burglary',
  hint: 'Home, business or building',
  sortOrder: 1,
  pattern: 'Burglary',
  followsStateCharges: false,
  charges: [
    charge({ id: 'c3', name: 'BURGLARY OF HABITATION', status: 'SwitchedOff' }),
    charge({ id: 'c4', name: 'CRIMINAL TRESPASS', outsidePattern: true }),
  ],
  edition: 2,
});
const information = type({
  id: 't3',
  key: 'information',
  name: 'Other information report',
  hint: '',
  group: 'NoCrime',
  sortOrder: 2,
  pattern: 'Information',
  followsStateCharges: true,
  charges: [],
  edition: 1,
});
const shoplifting = type({
  id: 't4',
  // A key a configuration file brought in: neither a default's nor one the server gives a type added here ("own-…").
  key: 'shop-theft',
  name: 'Shoplifting',
  hint: '',
  sortOrder: 3,
  isActive: false,
  kind: 'Shoplifting',
  openParts: ['Witness'],
  followsStateCharges: false,
  canFollowStateCharges: false,
  charges: [charge()],
  edition: 7,
});

const listOf = (...types: EntryType[]): EntryTypeList => ({ types, patterns, orderEdition: 'order-1', maxActive: 40 });

const problem = (status: number, code: string, more: object = {}) =>
  new ApiProblem(status, { status, code, title: 'Refused', ...more });

function show(client = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  return render(
    <QueryClientProvider client={client}>
      <EntryTypesScreen />
    </QueryClientProvider>,
  );
}

const dialog = () => screen.getByRole('dialog');
const row = (name: string) =>
  screen
    .getAllByRole('listitem')
    .find((li) => within(li).queryByRole('heading', { level: 3, name }) !== null) as HTMLElement;

/** Opens a select of the dialog and takes an option, by keyboard. */
async function choose(user: ReturnType<typeof userEvent.setup>, label: RegExp, option: string | RegExp) {
  within(dialog()).getByRole('button', { name: label }).focus();
  await user.keyboard('{Enter}');
  await user.click(await screen.findByRole('option', { name: option }));
}

beforeEach(() => {
  mock.permissions = ['admin.picklists', 'charge.read'];
  mock.required = [];
  mock.settingsError = null;
  mock.list.mockReset().mockResolvedValue(listOf(type(), burglary, information, shoplifting));
  mock.create.mockReset().mockResolvedValue(type({ id: 't9', key: 'own-9', name: 'Package taken from a porch' }));
  mock.update.mockReset().mockResolvedValue(type());
  mock.active.mockReset().mockResolvedValue(type());
  mock.order.mockReset().mockResolvedValue(listOf(burglary, type(), information, shoplifting));
});

describe('the Entry types page', () => {
  it('lists the types in their two groups with what each is, and passes axe', async () => {
    const { container } = show();
    const crime = within(await screen.findByRole('list', { name: 'What happened?' }));
    const noCrime = within(screen.getByRole('list', { name: 'No crime, but worth a report' }));
    expect(crime.getAllByRole('heading', { level: 3 }).map((h) => h.textContent)).toEqual([
      'Theft',
      'Burglary',
      'Shoplifting',
    ]);
    expect(noCrime.getAllByRole('heading', { level: 3 }).map((h) => h.textContent)).toEqual([
      'Other information report',
    ]);

    expect(row('Theft')).toHaveTextContent('Shoplifting, taken from a yard or porch');
    expect(row('Theft')).toHaveTextContent('On');
    expect(row('Theft')).toHaveTextContent('Asks like Theft · Asks the officer the kind');
    expect(row('Theft')).toHaveTextContent(
      'The usual charges for this state. The officer chooses one of its 2 charges.',
    );
    expect(
      within(within(row('Theft')).getByRole('list', { name: 'Charges of Theft' }))
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual(['THEFT CLASS C', 'THEFT PROP >=$100<$750']);

    expect(row('Shoplifting')).toHaveTextContent('Off');
    expect(row('Shoplifting')).toHaveTextContent(
      'Asks like Theft · Kind: From a shop’s shelves (23C) · Starts open: Witness',
    );
    expect(row('Shoplifting')).toHaveTextContent('Puts its charge on the report.');
    expect(row('Other information report')).toHaveTextContent('Puts no charge on the report.');

    expect(screen.getByText(/3 of 4 on; at most 40 can be on at once/)).toBeInTheDocument();
    expect(screen.getByText('Officers start new reports from this list')).toBeInTheDocument();
    // Every pattern whose page is built, by its own list.
    for (const pattern of patternsWithPage)
      expect(screen.getByText(/opens a page of its own/)).toHaveTextContent(`“${patternLabel(pattern)}”`);
    // Nothing is deleted: off is the end state.
    expect(screen.queryByRole('button', { name: /Delete/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says in words why a charge is not offered, and that one outside the pattern fills in no offense', async () => {
    show();
    await screen.findByRole('list', { name: 'What happened?' });
    const charges = within(within(row('Burglary')).getByRole('list', { name: 'Charges of Burglary' }))
      .getAllByRole('listitem')
      .map((li) => li.textContent);
    expect(charges).toEqual([
      'BURGLARY OF HABITATION (switched off)',
      'CRIMINAL TRESPASS (choosing it fills in no offense for the state report)',
    ]);
    // It names two, so it puts none on by itself, also while an officer is offered only one of them.
    expect(row('Burglary')).toHaveTextContent(
      'The officer chooses its charge or none: 1 of its 2 charges is offered today.',
    );
  });

  it('names a default’s offense code where the catalog has no such charge', async () => {
    mock.list.mockResolvedValue(
      listOf(type({ charges: [charge({ id: null, name: null, statute: null, level: null, status: 'NotInCatalog' })] })),
    );
    show();
    await screen.findByRole('list', { name: 'What happened?' });
    expect(within(row('Theft')).getByRole('list', { name: 'Charges of Theft' })).toHaveTextContent(
      'Offense code 23999999 (not in the catalog)',
    );
    expect(row('Theft')).toHaveTextContent('Puts no charge on the report: its charge is not offered today.');
  });

  it('says that a type that is no crime still asks for a charge, only where the agency requires one', async () => {
    const shown = show();
    await screen.findByRole('list', { name: 'What happened?' });
    expect(screen.queryByText(/requires a charge on every report/)).toBeNull();
    shown.unmount();

    mock.required = ['OccurredOn', 'Charge'];
    show();
    await screen.findByRole('list', { name: 'What happened?' });
    expect(screen.getByText(/requires a charge on every report/)).toHaveTextContent(
      'a type that is no crime (a missing person, found property, a welfare check, an information report) still asks the officer for one',
    );
  });

  it('says so when the agency’s requirement cannot be read, and never guesses it', async () => {
    mock.settingsError = problem(500, 'server-error');
    show();
    await screen.findByRole('list', { name: 'What happened?' });
    expect(
      screen.getByText(/Could not read whether your agency requires a charge on every report/),
    ).toBeInTheDocument();
    expect(screen.queryByText(/still asks the officer for one/)).toBeNull();
  });

  it('asks nothing of the server for somebody who may not manage them', () => {
    mock.permissions = [];
    show();
    expect(screen.getByText('Your role cannot manage entry types.')).toBeInTheDocument();
    expect(mock.list).not.toHaveBeenCalled();
  });
});

describe('adding a type', () => {
  it('reads what the pattern lets it choose from the server, and sends each answer with no edition', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a type' }));
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveFocus();
    // Nothing of a pattern is asked before one is chosen.
    expect(within(dialog()).queryByRole('button', { name: /Kind/ })).toBeNull();
    expect(within(dialog()).queryByRole('group', { name: 'Parts that start open' })).toBeNull();

    await user.type(within(dialog()).getByLabelText(/^Name/), ' Package taken from a porch ');
    await user.type(within(dialog()).getByLabelText(/^Hint/), 'Delivered, then gone');
    await choose(user, /Asks like/, 'Theft');
    // E1: a pattern that files an offense code is only for what the code covers.
    expect(dialog()).toHaveTextContent(
      'Fills in one of the offenses 23A to 23H for the state report, by the kind. Only for what that covers: a robbery or a sex offense goes on “Other information report” or the blank report.',
    );
    // The group follows the pattern until the administrator moves it.
    expect(within(dialog()).getByRole('radio', { name: 'What happened?' })).toBeChecked();

    await choose(user, /Kind/, 'From inside a building (23D)');
    const parts = within(within(dialog()).getByRole('group', { name: 'Parts that start open' }));
    expect(parts.getAllByRole('checkbox').map((box) => box.closest('label')?.textContent)).toEqual([
      'Suspect vehicle',
      'Witness',
      'Photographs and files',
    ]);
    await user.click(parts.getByRole('checkbox', { name: 'Photographs and files' }));
    await user.click(parts.getByRole('checkbox', { name: 'Suspect vehicle' }));
    await user.click(within(dialog()).getByRole('checkbox', { name: /Start the narrative from sentences/ }));

    // E3: one charge is put on the report, two or more are a list.
    const charges = within(dialog()).getByRole('group', { name: 'Charges' });
    expect(charges).toHaveTextContent(
      'One charge is put on the report. Two or more are a list the officer chooses from. Now: Puts no charge on the report.',
    );
    expect(charges).toHaveTextContent('This type names no charge.');
    await user.click(within(charges).getByRole('button', { name: 'Add a charge' }));
    expect(within(charges).getByRole('list', { name: 'This type’s charges' })).toHaveTextContent(
      'ROBBERYPC 29.02 · F2',
    );
    expect(charges).toHaveTextContent('Now: Puts its charge on the report.');

    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.create).toHaveBeenCalledTimes(1));
    expect(mock.create).toHaveBeenCalledWith({
      name: 'Package taken from a porch',
      hint: 'Delivered, then gone',
      group: 'Crime',
      pattern: 'Theft',
      kind: 'FromBuilding',
      // In the pattern's order, whatever order they were ticked in.
      openParts: ['SuspectVehicle', 'Files'],
      sentencesStartNarrative: false,
      chargeIds: ['c9'],
    });
    expect(await screen.findByText('“Package taken from a porch” is added, switched on.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('searches the charges in effect on the agency’s own date, not the browser’s or UTC’s', async () => {
    // 28 December in UTC, still the 27th in Chicago.
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-28T03:00:00Z') });
    try {
      const user = userEvent.setup();
      show();
      await user.click(await screen.findByRole('button', { name: 'Add a type' }));
      expect(mock.effectiveOn).toBe('2026-12-27');
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the group the administrator chose when a pattern is chosen after it', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a type' }));
    await user.click(within(dialog()).getByRole('radio', { name: 'No crime, but worth a report' }));
    await choose(user, /Asks like/, 'Theft');
    expect(within(dialog()).getByRole('radio', { name: 'No crime, but worth a report' })).toBeChecked();
  });

  it('says before the form is filled in that no more can be on, and opens it once one is off', async () => {
    mock.list.mockResolvedValue({ ...listOf(type(), burglary), maxActive: 2 });
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a type' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByText('2 types are on, the most there can be')).toBeInTheDocument();
    expect(screen.getByText('A new type is added switched on. Switch one off first.')).toBeInTheDocument();

    mock.list.mockResolvedValue({ ...listOf(type(), { ...burglary, isActive: false }), maxActive: 2 });
    await user.click(screen.getByRole('button', { name: 'Switch off Burglary' }));
    await screen.findByRole('button', { name: 'Switch on Burglary' });
    await user.click(screen.getByRole('button', { name: 'Add a type' }));
    expect(dialog()).toBeInTheDocument();
  });

  it('asks for a name and a pattern before the server is asked', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a type' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    expect(within(dialog()).getByText('Give the type a name.')).toBeInTheDocument();
    expect(within(dialog()).getByText('Choose what the type asks like.')).toBeInTheDocument();
    expect(mock.create).not.toHaveBeenCalled();
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveFocus();
  });

  it('a pattern that files nothing says so, and asks for neither a kind nor parts', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a type' }));
    await choose(user, /Asks like/, 'Other information report');
    expect(dialog()).toHaveTextContent('Fills in no offense for the state report. This can’t be changed later.');
    expect(within(dialog()).getByRole('radio', { name: 'No crime, but worth a report' })).toBeChecked();
    expect(within(dialog()).queryByRole('button', { name: /Kind/ })).toBeNull();
    expect(within(dialog()).queryByRole('group', { name: 'Parts that start open' })).toBeNull();
  });

  it('says that no more can be on at once, and keeps what was entered', async () => {
    mock.create.mockRejectedValue(
      problem(422, 'entry-type.too-many-active', {
        detail: 'At most 40 types can be on at once. Switch one off first.',
      }),
    );
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a type' }));
    await user.type(within(dialog()).getByLabelText(/^Name/), 'Porch theft');
    await choose(user, /Asks like/, 'Burglary');
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    expect(await within(dialog()).findByText('Not added: no more types can be switched on')).toBeInTheDocument();
    expect(dialog()).toHaveTextContent('At most 40 types can be on at once. Switch one off first.');
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveValue('Porch theft');
  });

  it('offers no charge search to somebody who may not read the catalog', async () => {
    mock.permissions = ['admin.picklists'];
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a type' }));
    expect(within(dialog()).queryByRole('button', { name: 'Add a charge' })).toBeNull();
    expect(dialog()).toHaveTextContent('Your role cannot search the charge catalog');
  });
});

describe('changing a type', () => {
  it('shows the pattern as fixed and sends the edition the change was made from', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Shoplifting' }));
    expect(dialog()).toHaveTextContent('Asks like Theft.');
    expect(dialog()).toHaveTextContent('This can’t be changed: add a type and switch this one off.');
    expect(within(dialog()).queryByRole('button', { name: /Asks like/ })).toBeNull();

    await user.clear(within(dialog()).getByLabelText(/^Name/));
    await user.type(within(dialog()).getByLabelText(/^Name/), 'Shop theft');
    await user.click(within(dialog()).getByRole('radio', { name: 'No crime, but worth a report' }));
    await choose(user, /Kind/, 'Ask the officer');
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(mock.update).toHaveBeenCalledTimes(1));
    expect(mock.update).toHaveBeenCalledWith('t4', {
      name: 'Shop theft',
      hint: '',
      group: 'NoCrime',
      pattern: 'Theft',
      kind: null,
      openParts: ['Witness'],
      sentencesStartNarrative: true,
      chargeIds: ['c1'],
      edition: 7,
    });
  });

  it('a default that follows its state says so, sends no charges, and can choose its own from those offered', async () => {
    mock.list.mockResolvedValue(
      listOf(
        type({ charges: [charge(), charge({ id: 'c2', name: 'THEFT PROP >=$100<$750', status: 'NotInEffect' })] }),
      ),
    );
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Theft' }));
    const charges = within(dialog()).getByRole('group', { name: 'Charges' });
    expect(
      within(within(charges).getByRole('list', { name: 'The usual charges for this state' }))
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual(['THEFT CLASS CClass C · MC', 'THEFT PROP >=$100<$750Class C · MCNot in effect today']);
    // Following the state, nothing is searched for or moved.
    expect(within(charges).queryByRole('button', { name: 'Add a charge' })).toBeNull();

    await user.type(within(dialog()).getByLabelText(/^Hint/), '!');
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenCalledTimes(1));
    expect(mock.update.mock.calls[0]?.[1]).not.toHaveProperty('chargeIds');
    expect(mock.update.mock.calls[0]?.[1]).toMatchObject({ edition: 4 });

    // Its own charges start from the usual ones an officer is offered today: the server would refuse the other as newly chosen.
    await user.click(await screen.findByRole('button', { name: 'Change Theft' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Choose its own charges' }));
    expect(
      within(within(dialog()).getByRole('list', { name: 'This type’s charges' })).getAllByRole('listitem'),
    ).toHaveLength(1);
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenCalledTimes(2));
    expect(mock.update.mock.calls[1]?.[1]).toMatchObject({ chargeIds: ['c1'], edition: 4 });
  });

  it('keeps the keyboard in the form for somebody who may not search the catalog', async () => {
    mock.permissions = ['admin.picklists'];
    mock.list.mockResolvedValue(listOf(type({ charges: [charge()] })));
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Theft' }));
    // The button pressed goes away and there is no search to go to: the button that undoes it takes the focus.
    await user.click(within(dialog()).getByRole('button', { name: 'Choose its own charges' }));
    await waitFor(() =>
      expect(within(dialog()).getByRole('button', { name: 'Use the usual charges again' })).toHaveFocus(),
    );
  });

  it('a default with its own charges can use the usual ones again; a type the agency added cannot', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Burglary' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Use the usual charges again' }));
    expect(dialog()).toHaveTextContent(
      'Once saved, the type’s own charges are taken off and it follows the usual charges for this state. If this state has none for it, it names no charge.',
    );
    // The button pressed is gone: the keyboard is on the one that undoes it.
    await waitFor(() => expect(within(dialog()).getByRole('button', { name: 'Keep its own charges' })).toHaveFocus());
    // Its own charges are not shown as the state's, and it can still keep them.
    expect(within(dialog()).queryByRole('list', { name: 'The usual charges for this state' })).toBeNull();
    await user.click(within(dialog()).getByRole('button', { name: 'Keep its own charges' }));
    expect(
      within(within(dialog()).getByRole('list', { name: 'This type’s charges' })).getAllByRole('listitem'),
    ).toHaveLength(2);
    await user.click(within(dialog()).getByRole('button', { name: 'Use the usual charges again' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenCalledTimes(1));
    expect(mock.update.mock.calls[0]?.[1]).not.toHaveProperty('chargeIds');

    // Whether a type can follow its state is the server's answer, not read from its key.
    await user.click(await screen.findByRole('button', { name: 'Change Shoplifting' }));
    expect(within(dialog()).queryByRole('button', { name: 'Use the usual charges again' })).toBeNull();
  });

  it('going back to its own charges keeps those added since the form opened', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Burglary' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Add a charge' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Use the usual charges again' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Keep its own charges' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenCalledTimes(1));
    expect(mock.update.mock.calls[0]?.[1]).toMatchObject({ chargeIds: ['c3', 'c4', 'c9'] });
  });

  it('a default that follows its state keeps the charges chosen while the form goes back and forth', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Theft' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Choose its own charges' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Take out THEFT CLASS C' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Add a charge' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Use the usual charges again' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Choose its own charges' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenCalledTimes(1));
    expect(mock.update.mock.calls[0]?.[1]).toMatchObject({ chargeIds: ['c2', 'c9'] });
  });

  it('a default with no usual charge says so, and does not speak of the state’s', async () => {
    const user = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'What happened?' });
    expect(row('Other information report')).not.toHaveTextContent('usual charges for this state');
    await user.click(await screen.findByRole('button', { name: 'Change Other information report' }));
    const charges = within(dialog()).getByRole('group', { name: 'Charges' });
    expect(charges).toHaveTextContent('This type has no usual charge. It names none until you choose.');
    expect(charges).not.toHaveTextContent('The usual charges for this state');
    await user.click(within(charges).getByRole('button', { name: 'Choose its own charges' }));
    expect(within(dialog()).getByRole('status')).toHaveTextContent(
      'The type has its own charges now, and names none yet.',
    );
  });

  it('takes the keyboard to the charges when they alone are refused, and reads the refusal with them', async () => {
    mock.update.mockRejectedValue(
      problem(400, 'validation', {
        errors: { 'ChargeIds[0]': ['"BURGLARY OF HABITATION" is switched off. Choose an active charge.'] },
      }),
    );
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Burglary' }));
    await user.type(within(dialog()).getByLabelText(/^Hint/), '!');
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    const charges = within(dialog()).getByRole('group', { name: 'Charges' });
    await waitFor(() => expect(charges).toHaveAccessibleDescription(/is switched off\. Choose an active charge\./));
    // The first button of the part, "Move … up", is turned off at the top: the next one takes the focus.
    await waitFor(() =>
      expect(within(charges).getByRole('button', { name: 'Move BURGLARY OF HABITATION down' })).toHaveFocus(),
    );
  });

  it('reorders and takes out charges by keyboard, and keeps one that has gone off', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Burglary' }));
    const names = () =>
      within(within(dialog()).getByRole('list', { name: 'This type’s charges' }))
        .getAllByRole('listitem')
        .map((li) => li.textContent);
    expect(names()[0]).toContain('BURGLARY OF HABITATION');
    expect(names()[0]).toContain('Switched off');
    expect(names()[1]).toContain('Choosing it fills in no offense for the state report');

    within(dialog()).getByRole('button', { name: 'Move CRIMINAL TRESPASS up' }).focus();
    await user.keyboard('{Enter}');
    expect(names()[0]).toContain('CRIMINAL TRESPASS');
    expect(within(dialog()).getByRole('status')).toHaveTextContent('CRIMINAL TRESPASS is now 1 of 2.');
    // The button pressed is off at the top: the keyboard stays with the charge.
    await waitFor(() =>
      expect(within(dialog()).getByRole('button', { name: 'Move CRIMINAL TRESPASS down' })).toHaveFocus(),
    );

    await user.click(within(dialog()).getByRole('button', { name: 'Add a charge' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Take out CRIMINAL TRESPASS' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenCalledTimes(1));
    expect(mock.update.mock.calls[0]?.[1]).toMatchObject({ chargeIds: ['c3', 'c9'], edition: 2 });
  });

  it('says with the save which charges still need a look', async () => {
    mock.update.mockResolvedValue(burglary);
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Burglary' }));
    await user.type(within(dialog()).getByLabelText(/^Hint/), '!');
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    expect(
      await screen.findByText(
        '“Burglary” is saved. One of its charges is not offered to officers today. One of its charges fills in no offense for the state report.',
      ),
    ).toBeInTheDocument();
  });

  it('refused because somebody saved it first: says so, keeps what was entered, and reads the list again', async () => {
    mock.update.mockRejectedValue(problem(409, 'concurrency'));
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Theft' }));
    await user.clear(within(dialog()).getByLabelText(/^Name/));
    await user.type(within(dialog()).getByLabelText(/^Name/), 'Theft or shoplifting');
    expect(mock.list).toHaveBeenCalledTimes(1);
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    expect(
      await within(dialog()).findByText('Not saved: somebody changed this type since you opened it'),
    ).toBeInTheDocument();
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveValue('Theft or shoplifting');
    await waitFor(() => expect(mock.list).toHaveBeenCalledTimes(2));
  });

  it('puts each refusal on the field it is about, by its code', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Shoplifting' }));
    await user.type(within(dialog()).getByLabelText(/^Hint/), 'x');

    mock.update.mockRejectedValueOnce(
      problem(422, 'entry-type.kind', { detail: "'Shoplifting' is not a kind of the Theft pattern." }),
    );
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(within(dialog()).getByRole('button', { name: /Kind/ })).toHaveAccessibleDescription(
        /'Shoplifting' is not a kind of the Theft pattern\./,
      ),
    );

    mock.update.mockRejectedValueOnce(
      problem(422, 'entry-type.parts', { detail: 'Not optional parts of the Theft pattern: Pseudonym.' }),
    );
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    expect(
      await within(within(dialog()).getByRole('group', { name: 'Parts that start open' })).findByRole('alert'),
    ).toHaveTextContent('Not optional parts of the Theft pattern: Pseudonym.');

    mock.update.mockRejectedValueOnce(
      problem(422, 'entry-type.pattern-fixed', { detail: 'A type stays on the pattern it was added on.' }),
    );
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    // The pattern is not a field of a change: said under the form.
    expect(await within(dialog()).findByText('A type stays on the pattern it was added on.')).toBeInTheDocument();

    mock.update.mockRejectedValueOnce(
      problem(400, 'validation', {
        errors: {
          'ChargeIds[0]': ['"ROBBERY" is switched off. Choose an active charge.'],
          'ChargeIds[1]': ['"THEFT" is not in effect today. Choose the charge in effect.'],
          Name: ['An agency keeps at most 200 types; change one of them.'],
        },
      }),
    );
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    expect(
      await within(within(dialog()).getByRole('group', { name: 'Charges' })).findByRole('alert'),
    ).toHaveTextContent(
      '"ROBBERY" is switched off. Choose an active charge. "THEFT" is not in effect today. Choose the charge in effect.',
    );
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveAccessibleDescription(
      /An agency keeps at most 200 types; change one of them\./,
    );
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveFocus();
  });

  it('asks before closing with something entered', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change Theft' }));
    await user.type(within(dialog()).getByLabelText(/^Hint/), '!');
    await user.click(within(dialog()).getByRole('button', { name: 'Cancel' }));
    const question = await screen.findByRole('alertdialog', { name: 'Close without saving?' });
    await user.click(within(question).getByRole('button', { name: 'Discard' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(mock.update).not.toHaveBeenCalled();
  });
});

describe('switching a type off and on', () => {
  it('sends the type with its edition, and says what it means', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Switch off Theft' }));
    await waitFor(() => expect(mock.active).toHaveBeenCalledTimes(1));
    expect(mock.active).toHaveBeenCalledWith(expect.objectContaining({ id: 't1', edition: 4 }), false);
    expect(await screen.findByText('“Theft” is switched off: no new report starts from it.')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Switch on Shoplifting' }));
    await waitFor(() => expect(mock.active).toHaveBeenCalledTimes(2));
    expect(mock.active).toHaveBeenLastCalledWith(expect.objectContaining({ id: 't4', edition: 7 }), true);
  });

  it('refused because somebody changed it first: says so and shows the list as it is now', async () => {
    mock.active.mockRejectedValue(problem(409, 'concurrency'));
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Switch off Theft' }));
    expect(await screen.findByText('Nothing was changed: somebody changed this type first')).toBeInTheDocument();
    expect(mock.list).toHaveBeenCalledTimes(2);
  });

  it('refused because too many are on: says to switch one off first', async () => {
    mock.active.mockRejectedValue(problem(422, 'entry-type.too-many-active'));
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Switch on Shoplifting' }));
    expect(await screen.findByText('Not switched on: no more types can be on at once')).toBeInTheDocument();
    expect(screen.getByText('Switch one off first.')).toBeInTheDocument();
  });
});

describe('the order', () => {
  it('moves a type among those of its group by keyboard, and sends every type with the order it was read in', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change the order' }));
    const crime = within(within(dialog()).getByRole('region', { name: 'What happened?' }));
    expect(crime.getAllByRole('listitem').map((li) => li.textContent)).toEqual([
      '1Theft',
      '2Burglary',
      '3ShopliftingOff',
    ]);
    // The first of a group goes no higher, the last no lower, and the other group's types are not its neighbours.
    expect(crime.getByRole('button', { name: 'Move Theft up' })).toBeDisabled();
    expect(crime.getByRole('button', { name: 'Move Shoplifting down' })).toBeDisabled();
    expect(within(dialog()).getByRole('button', { name: 'Move Other information report up' })).toBeDisabled();
    expect(within(dialog()).getByRole('button', { name: 'Move Other information report down' })).toBeDisabled();

    crime.getByRole('button', { name: 'Move Burglary up' }).focus();
    await user.keyboard('{Enter}');
    expect(crime.getAllByRole('listitem').map((li) => li.textContent)).toEqual([
      '1Burglary',
      '2Theft',
      '3ShopliftingOff',
    ]);
    expect(within(dialog()).getByRole('status')).toHaveTextContent('Burglary is now 1 of 3.');
    await waitFor(() => expect(crime.getByRole('button', { name: 'Move Burglary down' })).toHaveFocus());

    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    await waitFor(() => expect(mock.order).toHaveBeenCalledTimes(1));
    // Each group's types in their order, one group after the other.
    expect(mock.order).toHaveBeenCalledWith(['t2', 't1', 't4', 't3'], 'order-1');
    expect(await screen.findByText('The order is saved.')).toBeInTheDocument();
  });

  it('sends nothing when nothing was moved', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change the order' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(mock.order).not.toHaveBeenCalled();
  });

  it('names the order the list had at the first move, also when it was read again behind it', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const user = userEvent.setup();
    show(client);
    await user.click(await screen.findByRole('button', { name: 'Change the order' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Move Burglary up' }));
    // Somebody else saves an order, and the list is read again by itself, as on a return to the window.
    mock.list.mockResolvedValue({ ...listOf(shoplifting, type(), burglary, information), orderEdition: 'order-2' });
    await client.refetchQueries({ queryKey: ['entry-types'] });
    mock.order.mockRejectedValueOnce(problem(409, 'concurrency'));
    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    await waitFor(() => expect(mock.order).toHaveBeenCalledWith(['t2', 't1', 't4', 't3'], 'order-1'));
    // Told of it, the administrator saves over the list as it is now.
    await within(dialog()).findByText('Not saved: somebody changed the list while you were ordering it');
    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    await waitFor(() => expect(mock.order).toHaveBeenLastCalledWith(['t2', 't1', 't4', 't3'], 'order-2'));
  });

  it('takes the order read again before anything is moved, since the move is made over it', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const user = userEvent.setup();
    show(client);
    await user.click(await screen.findByRole('button', { name: 'Change the order' }));
    mock.list.mockResolvedValue({ ...listOf(shoplifting, type(), burglary, information), orderEdition: 'order-2' });
    await client.refetchQueries({ queryKey: ['entry-types'] });
    const crime = within(within(dialog()).getByRole('region', { name: 'What happened?' }));
    await waitFor(() => expect(crime.getAllByRole('listitem')[0]).toHaveTextContent('Shoplifting'));
    await user.click(within(dialog()).getByRole('button', { name: 'Move Burglary up' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    await waitFor(() => expect(mock.order).toHaveBeenCalledWith(['t4', 't2', 't1', 't3'], 'order-2'));
  });

  it('refused because the list changed: keeps the order made, over the list as it is now, and saves with the new edition', async () => {
    mock.order.mockRejectedValueOnce(problem(409, 'concurrency'));
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change the order' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Move Burglary up' }));
    const added = type({ id: 't5', key: 'own-5', name: 'Porch theft', sortOrder: 4 });
    mock.list.mockResolvedValue({
      ...listOf(type(), burglary, information, shoplifting, added),
      orderEdition: 'order-2',
    });
    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    expect(
      await within(dialog()).findByText('Not saved: somebody changed the list while you were ordering it'),
    ).toBeInTheDocument();
    const crime = within(within(dialog()).getByRole('region', { name: 'What happened?' }));
    await waitFor(() =>
      expect(crime.getAllByRole('listitem').map((li) => li.textContent)).toEqual([
        '1Burglary',
        '2Theft',
        '3ShopliftingOff',
        '4Porch theft',
      ]),
    );
    mock.order.mockResolvedValue(listOf(burglary, type(), shoplifting, added, information));
    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    await waitFor(() => expect(mock.order).toHaveBeenCalledTimes(2));
    expect(mock.order).toHaveBeenLastCalledWith(['t2', 't1', 't4', 't5', 't3'], 'order-2');
  });
});

describe('the words and the request', () => {
  it('spells out a name the screen has no words for, so a new pattern, kind or part still shows', () => {
    expect(spelt('SuspectVehicle')).toBe('Suspect vehicle');
    expect(kindLabel(theftPattern, 'FromBuilding')).toBe('From inside a building (23D)');
    expect(kindLabel({ ...theftPattern, kinds: [{ code: 'FromAPorch', offenseCode: '23H' }] }, 'FromAPorch')).toBe(
      'From a porch (23H)',
    );
    expect(kindLabel(undefined, 'Shoplifting')).toBe('Shoplifting');
  });

  it('says what a pattern fills in from the codes the server lists', () => {
    expect(codeList(['23A', '23B', '23C'])).toBe('23A to 23C');
    expect(codeList(['35A', '35B', '520'])).toBe('35A, 35B, 520');
    expect(codeList(['23F', '23G'])).toBe('23F, 23G');
    expect(filesWords(burglaryPattern)).toBe('Fills in the offense 220 for the state report.');
    expect(filesWords(informationPattern)).toBe('Fills in no offense for the state report.');
    expect(filesWords(theftPattern)).toBe('Fills in one of the offenses 23A to 23H for the state report, by the kind.');
    // Without kinds the entries decide, and a report can carry both.
    expect(filesWords({ ...burglaryPattern, name: 'VehicleBurglary', offenseCodes: ['23F', '23G'] })).toBe(
      'Fills in one or more of the offenses 23F, 23G for the state report, by what the officer enters.',
    );
  });

  it('puts a charge on the report only for a type that names exactly one, offered today', () => {
    expect(chargeRule(0, 0)).toBe('Puts no charge on the report.');
    expect(chargeRule(1, 1)).toBe('Puts its charge on the report.');
    expect(chargeRule(1, 0)).toBe('Puts no charge on the report: its charge is not offered today.');
    // Two named with one offered is still the officer's choice: the server puts none on.
    expect(chargeRule(2, 1)).toBe('The officer chooses its charge or none: 1 of its 2 charges is offered today.');
    expect(chargeRule(3, 0)).toBe('Puts no charge on the report: none of its 3 charges is offered today.');
    expect(chargeRule(7, 7)).toBe('The officer chooses one of its 7 charges.');
    expect(chargeRule(7, 5)).toBe('The officer chooses one of its 5 charges.');
  });

  it('sends a type that follows its state with no charges at all, and one of its own with an empty list', () => {
    expect(toRequest(draftOf(type()), theftPattern, 4)).not.toHaveProperty('chargeIds');
    expect(toRequest(draftOf(type({ followsStateCharges: false, charges: [] })), theftPattern, 4)).toMatchObject({
      chargeIds: [],
      edition: 4,
    });
  });
});
