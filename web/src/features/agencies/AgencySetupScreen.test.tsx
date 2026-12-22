// The setup wizard mounted with the setup defaults as a fixture: the router and the API are replaced, so this checks
// what the screen asks, previews and sends, and what it shows from what the server answers.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { ReactNode } from 'react';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { SetupDefaults, SetupRegionValue } from './api';

const blocker: { shouldBlock: () => boolean } = { shouldBlock: () => false };
const setUpAgency = vi.fn();
/** What the region gives the agency being set up; none unless a test sets it. */
let regionValues: SetupRegionValue[] = [];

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
  stillToAdd: ["The agency's first administrator: add them on the Users page."],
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
    queryFn: () => Promise.resolve({ ...defaults, fromRegion: regionValues }),
  },
  setUpAgency: (...args: unknown[]) => setUpAgency(...args) as unknown,
}));

const { AgencySetupScreen } = await import('./AgencySetupScreen');

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <AgencySetupScreen />
    </QueryClientProvider>,
  );
}

const textbox = (name: RegExp) => screen.getByRole('textbox', { name });

async function fillAgency(u: ReturnType<typeof userEvent.setup>) {
  await u.type(await screen.findByRole('textbox', { name: /Agency name/ }), 'North Plano PD');
  await u.type(textbox(/Agency code/), 'npd');
  await u.click(screen.getByRole('button', { name: 'Next' }));
  await screen.findByRole('heading', { name: 'Step 2 of 3: Time and numbering' });
}

beforeEach(() => {
  setUpAgency.mockReset();
  regionValues = [];
});

describe('the agency setup wizard', () => {
  it('starts on the agency step with the jurisdiction state, and passes axe', async () => {
    const { container } = show();
    expect(await screen.findByRole('heading', { name: 'Step 1 of 3: Agency' })).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Setup steps' })).toBeInTheDocument();
    expect(screen.getByText('Agency', { selector: '[aria-current="step"]' })).toBeInTheDocument();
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
    expect(screen.getByRole('heading', { name: 'Step 1 of 3: Agency' })).toBeInTheDocument();
    await waitFor(() => expect(summary).toHaveFocus());
  });

  it('previews the time and the numbers, refuses a format with no year, and goes back with the values kept', async () => {
    const u = userEvent.setup();
    show();
    await fillAgency(u);
    expect(screen.getByRole('heading', { name: 'Step 2 of 3: Time and numbering' })).toHaveFocus();
    expect(screen.getByText(/Now in this zone: .* (CST|CDT)/)).toBeInTheDocument();

    const incident = textbox(/Incident number format/);
    await u.clear(incident);
    await u.type(incident, 'INC-yy-xxxx');
    const year = String(new Date().getUTCFullYear() % 100).padStart(2, '0');
    expect(screen.getByText(`The first number this year: INC-${year}-0001`)).toBeInTheDocument();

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
    await fillAgency(u);
    await u.click(screen.getByRole('button', { name: 'Next' }));
    await screen.findByRole('heading', { name: 'Step 3 of 3: Review and set up' });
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
    });
    const u = userEvent.setup();
    show();
    await fillAgency(u);
    await u.click(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByRole('heading', { name: 'Step 3 of 3: Review and set up' })).toBeInTheDocument();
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
    await fillAgency(u);
    await u.click(screen.getByRole('button', { name: 'Next' }));
    await u.click(await screen.findByRole('button', { name: 'Set up the agency' }));
    expect(await screen.findByRole('heading', { name: 'Step 1 of 3: Agency' })).toBeInTheDocument();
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
    await fillAgency(u);
    await u.click(screen.getByRole('button', { name: 'Next' }));
    await u.click(await screen.findByRole('button', { name: 'Set up the agency' }));
    expect(await screen.findByRole('heading', { name: 'Step 2 of 3: Time and numbering' })).toBeInTheDocument();
    const summary = screen.getByRole('alert');
    expect(summary).toHaveTextContent('Time zone: It must be an IANA time zone, for example America/Chicago.');
    expect(summary).not.toHaveTextContent('Time zone: Time zone');
    await waitFor(() => expect(summary).toHaveFocus());
  });

  it('does not set the agency up from a double click on Next', async () => {
    const u = userEvent.setup();
    show();
    await fillAgency(u);
    await u.dblClick(screen.getByRole('button', { name: 'Next' }));
    expect(await screen.findByRole('heading', { name: 'Step 3 of 3: Review and set up' })).toBeInTheDocument();
    expect(setUpAgency).not.toHaveBeenCalled();
  });

  it('starts over for another agency with the focus on the page heading', async () => {
    setUpAgency.mockResolvedValue({
      agencyId: '11111111-1111-4111-8111-111111111111',
      name: 'North Plano PD',
      code: 'NPD',
      defaults: { agencyId: '11111111-1111-4111-8111-111111111111', settingsWritten: [], picklistsSeeded: [] },
    });
    const u = userEvent.setup();
    show();
    await fillAgency(u);
    await u.click(screen.getByRole('button', { name: 'Next' }));
    await u.click(await screen.findByRole('button', { name: 'Set up the agency' }));
    await u.click(await screen.findByRole('button', { name: 'Set up another agency' }));
    expect(await screen.findByRole('heading', { name: 'Set up an agency', level: 1 })).toHaveFocus();
    expect(textbox(/Agency name/)).toHaveValue('');
  });
});
