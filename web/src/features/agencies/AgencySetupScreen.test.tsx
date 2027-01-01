// The setup wizard mounted with the setup defaults as a fixture: the router and the API are replaced, so this checks
// what the screen asks, previews and sends, and what it shows from what the server answers.
import { notifyManager, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { ReactNode } from 'react';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { followAgencyChange, page, resetActiveAgencyForTests } from '../../auth/activeAgency';
import { expectSecretKeptNowhere, watchConsole } from '../../test/secretKeptNowhere';
import type { SetupDefaults, SetupRegionValue } from './api';

const blocker: { shouldBlock: () => boolean } = { shouldBlock: () => false };
const setUpAgency = vi.fn();
/** What the region gives the agency being set up; none unless a test sets it. */
let regionValues: SetupRegionValue[] = [];
/** Why the agency can't start without Records Clerk; nothing unless a test sets it. */
let recordsKept: string | null = null;
/** Why the defaults cannot be read; they can unless a test sets it. */
let defaultsFail: ApiProblem | undefined;
const PASSWORD = 'Kestrel-49-Harbor';

const defaults: SetupDefaults = {
  fields: [
    {
      field: 'state',
      key: 'AgencyState',
      title: 'State',
      description: '',
      kind: 'StateCode',
      required: true,
      defaultValue: 'TX',
      allowedValues: [
        { code: 'TX', label: 'Texas' },
        { code: 'OK', label: 'Oklahoma' },
      ],
      suggestions: [],
    },
    {
      field: 'timeZoneId',
      key: 'TimeZoneId',
      title: 'Time zone',
      description: '',
      kind: 'TimeZone',
      required: true,
      defaultValue: 'America/Chicago',
      allowedValues: [],
      suggestions: ['America/New_York', 'America/Chicago'],
    },
    {
      field: 'timeDisplayFormat',
      key: 'TimeDisplayFormat',
      title: 'Clock',
      description: '',
      kind: 'Choice',
      required: false,
      defaultValue: '24h',
      allowedValues: [
        { code: '24h', label: '24-hour (14:05)' },
        { code: '12h', label: '12-hour (2:05 PM)' },
      ],
      suggestions: [],
    },
    ...(['Incident', 'Arrest', 'Citation'] as const).map((kind) => ({
      field: `${kind.toLowerCase()}Format`,
      key: `${kind}Format`,
      title: `${kind} number format`,
      description: '',
      kind: 'NumberFormat' as const,
      required: false,
      defaultValue: kind === 'Incident' ? 'yyyy-xxxxxx' : `${kind === 'Arrest' ? 'AR' : 'CT'}-yyyy-xxxxxx`,
      allowedValues: [],
      suggestions: [],
    })),
  ],
  fromRegion: [],
  applies: ['The state and time zone, and any clock or number format you chose that is not the default.'],
  stillToAdd: [
    "The agency's first administrator: add them on the Users page.",
    'Its units, on the Units page.',
    'Its rosters and beats.',
  ],
  administratorStillToAdd: "The agency's first administrator: add them on the Users page.",
  administratorRoles: [
    { name: 'Admin', displayName: 'Administrator' },
    { name: 'CommandStaff', displayName: 'Command Staff' },
    { name: 'RecordsClerk', displayName: 'Records Clerk' },
  ],
  roles: [
    {
      role: 'Admin',
      name: 'Administrator',
      description: 'Manages the agency.',
      notRetired: 'The Admin role can’t be retired.',
    },
    { role: 'CommandStaff', name: 'Command Staff', description: 'Reads everything.', notRetired: null },
    { role: 'RecordsClerk', name: 'Records Clerk', description: 'Keeps the records.', notRetired: null },
  ],
  defaultUnits: [
    { name: 'Property Crimes', code: 'PropertyCrimes' },
    { name: 'Narcotics', code: 'Narcotics' },
  ],
  unitsStillToAdd: 'Its units, on the Units page.',
};

vi.mock('@tanstack/react-router', () => ({
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: () => boolean }) => {
    blocker.shouldBlock = shouldBlockFn;
    return { status: 'idle' };
  },
  // The router's Link renders its path under the app's base (/app).
  Link: ({ to, className, children }: { to: string; className?: string; children: ReactNode }) => (
    <a href={`/app${to}`} className={className}>
      {children}
    </a>
  ),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  setupDefaultsQuery: {
    queryKey: ['agencies', 'setup-defaults'],
    queryFn: () =>
      defaultsFail
        ? Promise.reject(defaultsFail)
        : Promise.resolve({
            ...defaults,
            fromRegion: regionValues,
            roles: defaults.roles.map((role) =>
              role.role === 'RecordsClerk' ? { ...role, notRetired: recordsKept } : role,
            ),
          }),
  },
  setUpAgency: (...args: unknown[]) => setUpAgency(...args) as unknown,
}));

const { AgencySetupScreen } = await import('./AgencySetupScreen');

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <AgencySetupScreen />
    </QueryClientProvider>,
  );
  return { ...view, client };
}

const textbox = (name: RegExp) => screen.getByRole('textbox', { name });

async function fillAgency(u: ReturnType<typeof userEvent.setup>) {
  await u.type(await screen.findByRole('textbox', { name: /Agency name/ }), 'North Plano PD');
  await u.type(textbox(/Agency code/), 'npd');
  await u.click(screen.getByRole('button', { name: 'Next' }));
  await screen.findByRole('heading', { name: 'Step 2 of 6: Time and numbering' });
}

const next = (u: ReturnType<typeof userEvent.setup>) => u.click(screen.getByRole('button', { name: 'Next' }));

async function toRoles(u: ReturnType<typeof userEvent.setup>) {
  await fillAgency(u);
  await next(u);
  await screen.findByRole('heading', { name: 'Step 3 of 6: Roles' });
}

async function toUnits(u: ReturnType<typeof userEvent.setup>) {
  await toRoles(u);
  await next(u);
  await screen.findByRole('heading', { name: 'Step 4 of 6: Units' });
}

/** From the first step to the first administrator's: every standard role, and no unit. */
async function toAdministrator(u: ReturnType<typeof userEvent.setup>) {
  await toUnits(u);
  await next(u);
  await screen.findByRole('heading', { name: 'Step 5 of 6: First administrator' });
}

/** From the first step to the review, leaving the first administrator for later. */
async function toReviewWithout(u: ReturnType<typeof userEvent.setup>) {
  await toAdministrator(u);
  await u.click(screen.getByRole('checkbox', { name: 'Create their account now' }));
  await next(u);
  await screen.findByRole('heading', { name: 'Step 6 of 6: Review and set up' });
}

/** From the first step to the review, with the first administrator entered. */
async function toReviewWith(u: ReturnType<typeof userEvent.setup>) {
  await toAdministrator(u);
  await u.type(textbox(/First name/), 'Dana');
  await u.type(textbox(/Last name/), 'Reyes');
  await u.type(textbox(/E-mail address/), 'dana@example.gov');
  await next(u);
  await screen.findByRole('heading', { name: 'Step 6 of 6: Review and set up' });
}

/** Every role as the code has it, and no unit (AgencyStructureSetUp.None). */
const noStructure = { rolesRenamed: [], rolesRetired: [], unitsCreated: 0 };

/** What the server answers, with the first administrator's account or what became of it. */
const agencySetUp = (administrator: object = { administrator: null, administratorNotCreated: null }) => ({
  agencyId: '11111111-1111-4111-8111-111111111111',
  name: 'North Plano PD',
  code: 'NPD',
  defaults: { agencyId: '11111111-1111-4111-8111-111111111111', settingsWritten: [], picklistsSeeded: [] },
  structure: noStructure,
  ...administrator,
});

afterEach(() => vi.useRealTimers());

beforeEach(() => {
  setUpAgency.mockReset();
  regionValues = [];
  recordsKept = null;
  defaultsFail = undefined;
});

describe('the agency setup wizard', () => {
  it('starts on the agency step with the jurisdiction state, and passes axe', async () => {
    const { container } = show();
    expect(await screen.findByRole('heading', { name: 'Step 1 of 6: Agency' })).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Setup steps' })).toBeInTheDocument();
    expect(screen.getByText('Agency', { selector: '[aria-current="step"] > *' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /State/ })).toHaveTextContent('Texas (TX)');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('stays on a step until its fields are right, and lists what is wrong', async () => {
    const u = userEvent.setup();
    show();
    await u.type(await screen.findByRole('textbox', { name: /Agency code/ }), 'N P D');
    await u.click(screen.getByRole('button', { name: 'Next' }));
    const summary = await screen.findByRole('alert');
    expect(within(summary).getByText(/Agency name: Give the agency a name/)).toBeInTheDocument();
    expect(
      within(summary).getByText(/Agency code: The agency code holds letters, digits and hyphens only/),
    ).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Step 1 of 6: Agency' })).toBeInTheDocument();
    await waitFor(() => expect(summary).toHaveFocus());
  });

  it('previews the time and the numbers, refuses a format with no year, and goes back with the values kept', async () => {
    // New year in UTC, still 31 December 2026 in the agency's zone: the numbers take the agency's year.
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2027-01-01T00:30:00Z') });
    const u = userEvent.setup();
    show();
    await fillAgency(u);
    expect(screen.getByRole('heading', { name: 'Step 2 of 6: Time and numbering' })).toHaveFocus();
    expect(screen.getByText(/Now in this zone: .* (CST|CDT)/)).toBeInTheDocument();

    const incident = textbox(/Incident number format/);
    await u.clear(incident);
    await u.type(incident, 'INC-yy-xxxx');
    expect(screen.getByText('The first number this year: INC-26-0001')).toBeInTheDocument();

    const arrest = textbox(/Arrest number format/);
    await u.clear(arrest);
    await u.type(arrest, 'AR-xxxx');
    await u.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByText(/Arrest number format: A format needs the year/)).toBeInTheDocument();

    await u.click(screen.getByRole('button', { name: 'Back' }));
    expect(textbox(/Agency name/)).toHaveValue('North Plano PD');
  });

  it('takes a zone it does not list, typed by its id', async () => {
    const u = userEvent.setup();
    show();
    await fillAgency(u);
    await u.click(screen.getByRole('button', { name: /Time zone/ }));
    await u.click(await screen.findByRole('option', { name: 'Another zone…' }));
    const zone = textbox(/Time zone/);
    await u.type(zone, 'America/Indiana/Indianapolis');
    expect(screen.getByText(/Now in this zone:/)).toBeInTheDocument();
    await u.clear(zone);
    await u.type(zone, 'Mars/Olympus');
    expect(screen.getByText(/Not a zone this browser knows/)).toBeInTheDocument();
  });

  it('lists what the agency has from its region before and after set-up', async () => {
    setUpAgency.mockResolvedValue({
      agencyId: '11111111-1111-4111-8111-111111111111',
      name: 'North Plano PD',
      code: 'NPD',
      defaults: {
        agencyId: '11111111-1111-4111-8111-111111111111',
        settingsWritten: ['AgencyState'],
        picklistsSeeded: [],
      },
      structure: noStructure,
    });
    regionValues = [
      { key: 'Limit', title: 'Session limit', value: '10 hours', lock: 'Limit', regionOnly: false },
      { key: 'Fixed', title: 'Close rule', value: 'No', lock: 'Fixed', regionOnly: false },
      { key: 'Open', title: 'Idle lock', value: '20 minutes', lock: 'None', regionOnly: false },
      { key: 'Only', title: 'Name linking', value: 'Yes', lock: 'None', regionOnly: true },
    ];
    const expected = [
      'Session limit: 10 hours (a limit: the agency may be stricter, never looser)',
      'Close rule: No (locked: the agency can’t choose its own)',
      'Idle lock: 20 minutes (the agency may choose its own)',
      'Name linking: Yes (one value for the whole region)',
    ];
    const listed = () =>
      within(screen.getByRole('region', { name: 'What it has from the region' }))
        .getAllByRole('listitem')
        .map((item) => item.textContent);
    const u = userEvent.setup();
    show();
    await toReviewWithout(u);
    expect(listed()).toEqual(expected);

    await u.click(screen.getByRole('button', { name: 'Set up the agency' }));
    await screen.findByRole('heading', { name: 'North Plano PD (NPD) is set up', level: 1 });
    expect(listed()).toEqual(expected);
    expect(
      screen.getByText('Settings: State. Every other setting follows the region’s value or its recommended default.'),
    ).toBeInTheDocument();
  });

  it('reviews the choices, sets the agency up, and names what was stored and what to add next', async () => {
    setUpAgency.mockResolvedValue({
      agencyId: '11111111-1111-4111-8111-111111111111',
      name: 'North Plano PD',
      code: 'NPD',
      defaults: {
        agencyId: '11111111-1111-4111-8111-111111111111',
        settingsWritten: ['AgencyState', 'TimeZoneId'],
        picklistsSeeded: ['A', 'B'],
      },
      structure: noStructure,
    });
    const u = userEvent.setup();
    show();
    await toReviewWithout(u);
    expect(screen.getByText('Not now: add them on the Users page')).toBeInTheDocument();
    expect(screen.getByText(defaults.administratorStillToAdd)).toBeInTheDocument();
    expect(screen.getByText('NPD')).toBeInTheDocument();
    expect(screen.getByText('Central (America/Chicago)')).toBeInTheDocument();
    expect(screen.getByText('What the agency adds itself')).toBeInTheDocument();
    expect(screen.queryByText('What it has from the region')).not.toBeInTheDocument();
    expect(blocker.shouldBlock()).toBe(true);

    await u.click(screen.getByRole('button', { name: 'Set up the agency' }));
    expect(await screen.findByRole('heading', { name: 'North Plano PD (NPD) is set up', level: 1 })).toHaveFocus();
    expect(setUpAgency).toHaveBeenCalledWith({
      name: 'North Plano PD',
      code: 'npd',
      state: 'TX',
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      incidentFormat: 'yyyy-xxxxxx',
      arrestFormat: 'AR-yyyy-xxxxxx',
      citationFormat: 'CT-yyyy-xxxxxx',
    });
    expect(
      screen.getByText('Settings: State, Time zone. Every other setting follows its recommended default.'),
    ).toBeInTheDocument();
    expect(screen.getByText('2 picklists were given their default items.')).toBeInTheDocument();
    // The React Users screen (classic B1b), reached inside the app.
    expect(screen.getByRole('link', { name: 'Add the first administrator on the Users page' })).toHaveAttribute(
      'href',
      '/app/admin/users',
    );
    expect(blocker.shouldBlock()).toBe(false);
  });

  it("puts the server's refusal on its field, on that field's step", async () => {
    setUpAgency.mockRejectedValue(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        title: 'Validation failed',
        errors: { Code: ['Another agency in your jurisdiction uses the code NPD.'] },
      }),
    );
    const u = userEvent.setup();
    show();
    await toReviewWithout(u);
    await u.click(screen.getByRole('button', { name: 'Set up the agency' }));
    expect(await screen.findByRole('heading', { name: 'Step 1 of 6: Agency' })).toBeInTheDocument();
    expect(textbox(/Agency code/)).toHaveAccessibleDescription(/Another agency in your jurisdiction uses the code NPD/);
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Agency code: Another agency in your jurisdiction uses the code NPD.',
    );
    // The summary takes the focus, as after any failed submit, not the step's heading.
    await waitFor(() => expect(screen.getByRole('alert')).toHaveFocus());
  });

  it("moves to a refused setting's step, without its title twice", async () => {
    setUpAgency.mockRejectedValue(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        title: 'Validation failed',
        errors: { TimeZoneId: ['Time zone must be an IANA time zone, for example America/Chicago.'] },
      }),
    );
    const u = userEvent.setup();
    show();
    await toReviewWithout(u);
    await u.click(screen.getByRole('button', { name: 'Set up the agency' }));
    expect(await screen.findByRole('heading', { name: 'Step 2 of 6: Time and numbering' })).toBeInTheDocument();
    const summary = screen.getByRole('alert');
    expect(summary).toHaveTextContent('Time zone: It must be an IANA time zone, for example America/Chicago.');
    expect(summary).not.toHaveTextContent('Time zone: Time zone');
    await waitFor(() => expect(summary).toHaveFocus());
  });

  it('does not set the agency up from a double click on Next', async () => {
    const u = userEvent.setup();
    show();
    await toAdministrator(u);
    await u.click(screen.getByRole('checkbox', { name: 'Create their account now' }));
    await u.dblClick(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByRole('heading', { name: 'Step 6 of 6: Review and set up' })).toBeInTheDocument();
    expect(setUpAgency).not.toHaveBeenCalled();
  });

  it('starts over for another agency with the focus on the page heading', async () => {
    setUpAgency.mockResolvedValue({
      agencyId: '11111111-1111-4111-8111-111111111111',
      name: 'North Plano PD',
      code: 'NPD',
      defaults: { agencyId: '11111111-1111-4111-8111-111111111111', settingsWritten: [], picklistsSeeded: [] },
      structure: noStructure,
    });
    const u = userEvent.setup();
    show();
    await toReviewWithout(u);
    await u.click(screen.getByRole('button', { name: 'Set up the agency' }));
    await u.click(await screen.findByRole('button', { name: 'Set up another agency' }));
    expect(await screen.findByRole('heading', { name: 'Set up an agency', level: 1 })).toHaveFocus();
    expect(textbox(/Agency name/)).toHaveValue('');
  });

  describe('the roles and units', () => {
    const rename = (u: ReturnType<typeof userEvent.setup>, role: string) =>
      u.click(screen.getByRole('button', { name: new RegExp(`^Rename\\s*${role}$`) }));
    const role = (name: string) => screen.getByRole('checkbox', { name });
    const unitNames = () =>
      screen.getAllByRole('textbox', { name: /^Name/ }).map((box) => (box as HTMLInputElement).value);

    it('starts with every standard role ticked and nothing to type, says what each is for, and passes axe', async () => {
      const u = userEvent.setup();
      const { container } = show();
      await toRoles(u);
      expect(screen.getByRole('heading', { name: 'Step 3 of 6: Roles' })).toHaveFocus();
      expect(screen.getAllByRole('checkbox').map((box) => (box as HTMLInputElement).checked)).toEqual([
        true,
        true,
        true,
      ]);
      expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
      // What it is for, without its name again; and for one that can't be left out, why.
      expect(role('Command Staff')).toHaveAccessibleDescription('Reads everything.');
      expect(role('Administrator')).toHaveAccessibleDescription('Manages the agency. The Admin role can’t be retired.');
      await u.click(role('Administrator'));
      expect(role('Administrator')).toBeChecked();
      expect((await axe(container)).violations).toEqual([]);

      await next(u);
      expect(await screen.findByRole('heading', { name: 'Step 4 of 6: Units' })).toHaveFocus();
      expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
      expect((await axe(container)).violations).toEqual([]);
    });

    it('gives a role the agency’s name, refuses another standard role’s, and keeps what was typed', async () => {
      const u = userEvent.setup();
      const { container } = show();
      await toRoles(u);
      await rename(u, 'Command Staff');
      const name = textbox(/Name for Command Staff/);
      expect(name).toHaveFocus();
      expect(name).toHaveAttribute('placeholder', 'Command Staff');
      await u.type(name, 'Records Clerk');
      await next(u);
      const summary = await screen.findByRole('alert');
      const link = within(summary).getByRole('link', {
        name: 'Name for Command Staff: “Records Clerk” is the name of another standard role. Choose another name.',
      });
      await u.click(link);
      expect(name).toHaveFocus();
      expect((await axe(container)).violations).toEqual([]);

      await u.clear(name);
      await u.type(name, 'Senior staff');
      await next(u);
      await screen.findByRole('heading', { name: 'Step 4 of 6: Units' });
      await u.click(screen.getByRole('button', { name: 'Back' }));
      expect(textbox(/Name for Command Staff/)).toHaveValue('Senior staff');
      expect(screen.getByRole('heading', { name: 'Step 3 of 6: Roles' })).toHaveFocus();

      // A role left out is asked no name, and has the one it was given when it is ticked again.
      await u.click(role('Command Staff'));
      expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /^Rename\s*Command Staff$/ })).not.toBeInTheDocument();
      await u.click(role('Command Staff'));
      expect(textbox(/Name for Command Staff/)).toHaveValue('Senior staff');

      // Asked for and left empty, a name is not asked for again, and the focus stays on the box.
      await rename(u, 'Records Clerk');
      await u.click(role('Records Clerk'));
      await u.click(role('Records Clerk'));
      expect(role('Records Clerk')).toHaveFocus();
      expect(screen.queryByRole('textbox', { name: /Name for Records Clerk/ })).not.toBeInTheDocument();
    });

    it('lets a role left out be ticked again when the server has since said it can’t be, and then keeps it', async () => {
      const u = userEvent.setup();
      const { client } = show();
      await toRoles(u);
      await u.click(role('Records Clerk'));
      expect(role('Records Clerk')).not.toBeChecked();

      // Read again when the window has the focus back: they were given the role meanwhile.
      recordsKept = 'You hold the Records Clerk role, so it can’t be left out.';
      await act(async () => {
        await client.invalidateQueries({ queryKey: ['agencies', 'setup-defaults'] });
      });
      await waitFor(() => expect(role('Records Clerk')).toHaveAccessibleDescription(/You hold the Records Clerk role/));
      await u.click(role('Records Clerk'));
      expect(role('Records Clerk')).toBeChecked();
      await u.click(role('Records Clerk'));
      expect(role('Records Clerk')).toBeChecked();
    });

    it('adds units from the keyboard, starts from the usual ones, and removes one', async () => {
      const u = userEvent.setup();
      const { container } = show();
      await toUnits(u);
      await u.click(screen.getByRole('button', { name: 'Start with the usual investigative units' }));
      expect(unitNames()).toEqual(['Property Crimes', 'Narcotics']);
      expect(screen.getByRole('status')).toHaveTextContent('2 units');
      const addUnit = screen.getByRole('button', { name: 'Add a unit' });
      expect(addUnit).toHaveFocus();
      expect(screen.queryByRole('button', { name: /usual investigative units/ })).not.toBeInTheDocument();

      await u.click(addUnit);
      await u.keyboard('Patrol{Enter}K9 team{Tab}K9{Enter}');
      expect(unitNames()).toEqual(['Property Crimes', 'Narcotics', 'Patrol', 'K9 team', '']);
      expect(
        within(screen.getByRole('listitem', { name: 'Unit 5' })).getByRole('textbox', { name: /^Name/ }),
      ).toHaveFocus();
      expect((await axe(container)).violations).toEqual([]);

      await u.click(screen.getByRole('button', { name: 'Remove Narcotics' }));
      expect(unitNames()).toEqual(['Property Crimes', 'Patrol', 'K9 team', '']);
      expect(screen.getByRole('button', { name: 'Remove Patrol' })).toHaveFocus();

      // Enter in a unit with one after it goes there; in the empty row it is Next, which leaves that row out.
      await u.click(within(screen.getByRole('listitem', { name: 'Unit 3' })).getByRole('textbox', { name: /^Name/ }));
      await u.keyboard('{Enter}{Enter}');
      expect(await screen.findByRole('heading', { name: 'Step 5 of 6: First administrator' })).toBeInTheDocument();
    });

    it('names each unit box by its row, and drops a refusal the removed row caused', async () => {
      const u = userEvent.setup();
      show();
      await toUnits(u);
      await u.click(screen.getByRole('button', { name: 'Add a unit' }));
      await u.keyboard('Patrol{Enter}patrol');
      // The labels are the same in every row, so the row is part of each box's name.
      expect(screen.getByRole('textbox', { name: /^Name.*Unit 2$/ })).toHaveValue('patrol');
      expect(screen.getByRole('textbox', { name: /^Code.*Unit 1$/ })).toBeInTheDocument();

      await next(u);
      expect(await screen.findByRole('alert')).toHaveTextContent('There is already a unit called patrol in the list.');
      // The other of the two is removed: what is left repeats nothing.
      await u.click(screen.getByRole('button', { name: 'Remove Patrol' }));
      await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());
      expect(screen.getByRole('textbox', { name: /^Name.*Unit 1$/ })).not.toHaveAccessibleDescription(/already/);
    });

    it('refuses the same unit twice, at its row', async () => {
      const u = userEvent.setup();
      show();
      await toUnits(u);
      await u.click(screen.getByRole('button', { name: 'Add a unit' }));
      await u.keyboard('Patrol{Enter}patrol');
      await next(u);
      const summary = await screen.findByRole('alert');
      expect(summary).toHaveTextContent('Unit 2, name: There is already a unit called patrol in the list.');
      await u.click(within(summary).getByRole('link'));
      expect(screen.getAllByRole('textbox', { name: /^Name/ })[1]).toHaveFocus();
      // The refusal goes with its row.
      await u.click(screen.getByRole('button', { name: 'Remove patrol' }));
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Remove Patrol' })).toHaveFocus();
      await next(u);
      expect(await screen.findByRole('heading', { name: 'Step 5 of 6: First administrator' })).toBeInTheDocument();
    });

    it('reviews them, sends only what was changed, offers no role left out, and says what was done', async () => {
      setUpAgency.mockResolvedValue({
        ...agencySetUp({ administrator: { id: 'u1', temporaryPassword: PASSWORD }, administratorNotCreated: null }),
        structure: { rolesRenamed: ['Admin'], rolesRetired: ['CommandStaff'], unitsCreated: 2 },
      });
      const u = userEvent.setup();
      const { container } = show();
      await toRoles(u);
      await rename(u, 'Administrator');
      await u.keyboard('Office manager');
      await u.click(role('Command Staff'));
      await next(u);
      await u.click(await screen.findByRole('button', { name: 'Add a unit' }));
      await u.keyboard('Patrol{Enter}K9 team{Tab}K9');
      await next(u);
      await screen.findByRole('heading', { name: 'Step 5 of 6: First administrator' });
      expect(within(screen.getByRole('group', { name: 'Roles' })).getByText('Office manager')).toBeInTheDocument();
      expect(screen.queryByRole('checkbox', { name: 'Command Staff', hidden: true })).not.toBeInTheDocument();
      expect(screen.getByRole('checkbox', { name: 'Records Clerk', hidden: true })).toBeInTheDocument();
      await u.type(textbox(/First name/), 'Dana');
      await u.type(textbox(/Last name/), 'Reyes');
      await u.type(textbox(/E-mail address/), 'dana@example.gov');
      await next(u);

      await screen.findByRole('heading', { name: 'Step 6 of 6: Review and set up' });
      const reviewed = (term: string) => screen.getByText(term, { selector: 'dt' }).nextElementSibling;
      expect(reviewed('Roles')).toHaveTextContent(
        /2 of the 3 standard roles.*Renamed: Office manager \(Administrator\).*Left out: Command Staff/,
      );
      expect(reviewed('Units')).toHaveTextContent('Patrol, K9 team (K9)');
      expect(screen.queryByText(defaults.unitsStillToAdd)).not.toBeInTheDocument();
      expect((await axe(container)).violations).toEqual([]);
      await u.click(screen.getByRole('button', { name: /^Change\s*Units$/ }));
      expect(await screen.findByRole('heading', { name: 'Step 4 of 6: Units' })).toHaveFocus();
      await next(u);
      await next(u);

      await u.click(await screen.findByRole('button', { name: 'Set up the agency' }));
      expect(await screen.findByText('Roles renamed: Office manager (Administrator).')).toBeInTheDocument();
      expect(
        screen.getByText(/^Roles left out: Command Staff\. The Roles page lists them as retired/),
      ).toBeInTheDocument();
      expect(screen.getByText('2 units were added.')).toBeInTheDocument();
      expect(screen.queryByText(defaults.unitsStillToAdd)).not.toBeInTheDocument();
      expect(setUpAgency).toHaveBeenCalledExactlyOnceWith(
        expect.objectContaining({
          roles: [
            { role: 'Admin', name: 'Office manager', retire: false },
            { role: 'CommandStaff', retire: true },
          ],
          units: [{ name: 'Patrol' }, { name: 'K9 team', code: 'K9' }],
        }),
      );
      expect((await axe(container)).violations).toEqual([]);
    });

    it("puts the server's refusals on the rows they came from, on the first of their steps", async () => {
      setUpAgency.mockRejectedValue(
        new ApiProblem(400, {
          status: 400,
          code: 'validation',
          title: 'Validation failed',
          errors: {
            // The first role sent is the second on the screen, and the first unit sent is in the second row.
            'Roles[0].Name': ["A role's name cannot hold two spaces in a row."],
            'Roles[1].Retire': ['The Records Clerk role can’t be retired yet.'],
            'Units[0].Name': ['There is already a unit called Patrol in the list.'],
          },
        }),
      );
      const u = userEvent.setup();
      show();
      await toRoles(u);
      await rename(u, 'Command Staff');
      await u.keyboard('Senior  staff');
      await u.click(role('Records Clerk'));
      await next(u);
      await u.click(await screen.findByRole('button', { name: 'Add a unit' }));
      await u.click(screen.getByRole('button', { name: 'Add a unit' }));
      await u.keyboard('Patrol');
      await next(u);
      await u.click(await screen.findByRole('checkbox', { name: 'Create their account now' }));
      await next(u);
      await u.click(await screen.findByRole('button', { name: 'Set up the agency' }));

      expect(await screen.findByRole('heading', { name: 'Step 3 of 6: Roles' })).toBeInTheDocument();
      const summary = screen.getByRole('alert', { name: '2 fields need attention' });
      await waitFor(() => expect(summary).toHaveFocus());
      expect(textbox(/Name for Command Staff/)).toHaveAccessibleDescription(/cannot hold two spaces in a row/);
      expect(role('Records Clerk')).toHaveAccessibleDescription(/can’t be retired yet/);
      await u.click(within(summary).getByRole('link', { name: /^Records Clerk: / }));
      expect(role('Records Clerk')).toHaveFocus();
      // Both put right: the unit's refusal is met on its own step.
      await u.click(role('Records Clerk'));
      await u.clear(textbox(/Name for Command Staff/));
      await next(u);
      expect(await screen.findByRole('heading', { name: 'Step 4 of 6: Units' })).toBeInTheDocument();
    });
  });

  describe('the first administrator', () => {
    it('asks for their name and e-mail address, says which role they get, and passes axe', async () => {
      const u = userEvent.setup();
      const { container } = show();
      await toAdministrator(u);
      expect(screen.getByRole('checkbox', { name: 'Create their account now' })).toBeChecked();
      expect(within(screen.getByRole('group', { name: 'Roles' })).getByText('Administrator')).toBeInTheDocument();
      expect((await axe(container)).violations).toEqual([]);

      await next(u);
      const summary = await screen.findByRole('alert');
      expect(summary).toHaveTextContent('First name: Enter the first name.');
      expect(summary).toHaveTextContent('Last name: Enter the last name.');
      expect(summary).toHaveTextContent('E-mail address: Enter the e-mail address.');

      // Leaving them for later asks nothing more about them.
      await u.click(screen.getByRole('checkbox', { name: 'Create their account now' }));
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
      expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
      await next(u);
      expect(await screen.findByRole('heading', { name: 'Step 6 of 6: Review and set up' })).toBeInTheDocument();
    });

    it('reviews them, makes their account with the agency, and shows the temporary password once', async () => {
      setUpAgency.mockResolvedValue(
        agencySetUp({
          administrator: { id: 'u1', temporaryPassword: PASSWORD },
          administratorNotCreated: null,
        }),
      );
      const consoleCalls = watchConsole();
      const u = userEvent.setup();
      const { container, client } = show();
      await toAdministrator(u);
      await u.type(textbox(/First name/), 'Dana');
      await u.type(textbox(/Last name/), 'Reyes ');
      await u.type(textbox(/E-mail address/), 'dana@example.gov');
      await u.click(screen.getByText('Give other roles too'));
      expect(screen.queryByRole('checkbox', { name: 'Administrator' })).not.toBeInTheDocument();
      await u.click(screen.getByRole('checkbox', { name: 'Command Staff' }));
      await u.click(screen.getByRole('checkbox', { name: 'Records Clerk' }));
      await u.click(screen.getByRole('checkbox', { name: 'Command Staff' }));
      await next(u);

      await screen.findByRole('heading', { name: 'Step 6 of 6: Review and set up' });
      expect(screen.getByText('Dana Reyes, dana@example.gov')).toHaveTextContent('(Administrator, Records Clerk)');
      expect(screen.getByText(/The first administrator’s account/)).toBeInTheDocument();
      expect(screen.queryByText(defaults.administratorStillToAdd)).not.toBeInTheDocument();
      await u.click(screen.getByRole('button', { name: /^Change\s*First administrator$/ }));
      expect(textbox(/First name/)).toHaveValue('Dana');
      await next(u);

      await u.click(await screen.findByRole('button', { name: 'Set up the agency' }));
      expect(await screen.findByRole('heading', { name: 'North Plano PD (NPD) is set up', level: 1 })).toHaveFocus();
      expect(setUpAgency).toHaveBeenCalledWith(
        expect.objectContaining({
          administrator: {
            firstName: 'Dana',
            lastName: 'Reyes',
            email: 'dana@example.gov',
            roles: ['Admin', 'RecordsClerk'],
          },
        }),
      );
      const password = screen.getByRole('region', { name: 'Temporary password for Dana Reyes' });
      expect(password).toHaveTextContent(PASSWORD);
      expect(password).toHaveTextContent('The user must change it at first sign-in, within 7 days.');
      expect(within(password).getByRole('button', { name: 'Copy' })).toBeInTheDocument();
      expect(screen.queryByText(defaults.administratorStillToAdd)).not.toBeInTheDocument();
      expect(screen.getByText('Its rosters and beats.')).toBeInTheDocument();
      expect(screen.getByRole('link', { name: 'Go to the Users page' })).toHaveAttribute('href', '/app/admin/users');
      expect((await axe(container)).violations).toEqual([]);
      expectSecretKeptNowhere(PASSWORD, client, consoleCalls);

      // Another agency starts with nobody in it, and the password is gone.
      await u.click(screen.getByRole('button', { name: 'Set up another agency' }));
      expect(screen.queryByText(PASSWORD)).not.toBeInTheDocument();
      await toAdministrator(u);
      expect(textbox(/First name/)).toHaveValue('');
      expect(textbox(/E-mail address/)).toHaveValue('');
      expect(screen.getByRole('checkbox', { name: 'Records Clerk', hidden: true })).not.toBeChecked();
    });

    it('keeps the temporary password on screen when the defaults cannot be read again', async () => {
      setUpAgency.mockResolvedValue(
        agencySetUp({ administrator: { id: 'u1', temporaryPassword: PASSWORD }, administratorNotCreated: null }),
      );
      const u = userEvent.setup();
      const { client } = show();
      await toReviewWith(u);
      await u.click(screen.getByRole('button', { name: 'Set up the agency' }));
      expect(await screen.findByText(PASSWORD)).toBeInTheDocument();

      // Coming back to the window reads them again, and the server does not answer.
      defaultsFail = new ApiProblem(503, { title: 'Unavailable', status: 503 });
      await act(async () => {
        await client.invalidateQueries({ queryKey: ['agencies', 'setup-defaults'] });
        // The screen is told on a later tick, in the order things were scheduled: past this, it knows.
        await new Promise<void>((told) => notifyManager.schedule(told));
      });
      expect(client.getQueryState(['agencies', 'setup-defaults'])?.status).toBe('error');
      expect(screen.getByText(PASSWORD)).toBeInTheDocument();
    });

    it('keeps the temporary password on screen when the session moves into the new agency by itself', async () => {
      // Somebody who never chose an agency works in the first by name, which the new one may be (ActiveAgency.Resolve).
      setUpAgency.mockResolvedValue(
        agencySetUp({ administrator: { id: 'u1', temporaryPassword: PASSWORD }, administratorNotCreated: null }),
      );
      const load = vi.spyOn(page, 'load').mockImplementation(() => {});
      const u = userEvent.setup();
      const { client } = show();
      await toReviewWith(u);
      await u.click(screen.getByRole('button', { name: 'Set up the agency' }));
      expect(await screen.findByText(PASSWORD)).toBeInTheDocument();

      act(() => followAgencyChange(client, '11111111-1111-4111-8111-111111111111'));
      expect(load).not.toHaveBeenCalled();
      expect(screen.getByText(PASSWORD)).toBeInTheDocument();

      await u.click(screen.getByRole('button', { name: 'Set up another agency' }));
      expect(load).toHaveBeenCalledExactlyOnceWith(window.location.href);
      load.mockRestore();
      resetActiveAgencyForTests();
    });

    it('says when the agency is set up and the account was not made', async () => {
      const notCreated = 'The account was left with no role. Give it the Admin role on the Users page.';
      setUpAgency.mockResolvedValue(agencySetUp({ administrator: null, administratorNotCreated: notCreated }));
      const u = userEvent.setup();
      show();
      await toReviewWith(u);
      await u.click(screen.getByRole('button', { name: 'Set up the agency' }));
      expect(await screen.findByRole('heading', { name: 'North Plano PD (NPD) is set up', level: 1 })).toHaveFocus();
      expect(screen.getByText(notCreated)).toBeInTheDocument();
      expect(screen.queryByText(/Temporary password/)).not.toBeInTheDocument();
      // The message says what to do, and nothing beside it says to add somebody who may have an account.
      expect(screen.getByText('It is active, but its first administrator cannot sign in yet.')).toBeInTheDocument();
      expect(screen.getByText('The agency’s first administrator: see the message above.')).toBeInTheDocument();
      expect(screen.queryByText(defaults.administratorStillToAdd)).not.toBeInTheDocument();
      expect(screen.getByRole('link', { name: 'Go to the Users page' })).toBeInTheDocument();
    });

    it("puts the server's refusal of the account on its field", async () => {
      setUpAgency.mockRejectedValue(
        new ApiProblem(400, {
          status: 400,
          code: 'validation',
          title: 'Validation failed',
          errors: { 'Administrator.Email': ['Another account uses that e-mail address.'] },
        }),
      );
      const u = userEvent.setup();
      show();
      await toReviewWith(u);
      await u.click(screen.getByRole('button', { name: 'Set up the agency' }));
      expect(await screen.findByRole('heading', { name: 'Step 5 of 6: First administrator' })).toBeInTheDocument();
      expect(textbox(/E-mail address/)).toHaveAccessibleDescription(/Another account uses that e-mail address/);
      await waitFor(() => expect(screen.getByRole('alert')).toHaveFocus());
    });
  });
});
