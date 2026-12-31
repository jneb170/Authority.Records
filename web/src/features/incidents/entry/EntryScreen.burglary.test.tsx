// The burglary and vandalism pages (roadmap 4.13, entry by type, "Burglary", "Vandalism"): what fills.ts cannot reach. The questions
// that hang on "Did they get in?", the number of rooms, a vehicle and a building as an item, what was damaged as a list of its own,
// and what a change of type keeps and does not save.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { Permissions } from '../../../auth/permissions';
import { emptySection } from '../familyViolenceFixtures';

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
  Navigate: ({ to }: { to: string }) => <p>Sent to {to}</p>,
  useNavigate: () => () => Promise.resolve(),
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('../../../auth/session', async (original) => ({
  ...(await original<typeof import('../../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: (_: unknown, permission: string) => !lacking.includes(permission),
}));
vi.mock('../../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      ambiguousLocalTime: 'Ask',
      nonexistentLocalTime: 'Reject',
      state: 'TX',
      hotkeys: { save: 'Alt+S' },
      incidentReviewOn: true,
      nibrsReportsCargoTheft: true,
    },
  }),
}));

/** The permissions a test takes from the officer. */
let lacking: string[] = [];
const charge = (id: string, name: string, ...nibrsCodes: string[]) => ({
  id,
  name,
  statute: 'PC 31.03',
  level: 'Misdemeanor B',
  outsidePattern: false,
  nibrsCodes,
});
const type = (over: Record<string, unknown>) => ({
  hint: '',
  group: 'Crime',
  pattern: 'Theft',
  kind: null as string | null,
  openParts: [],
  putsChargeOn: false,
  sentencesStartNarrative: true,
  charges: [] as unknown[],
  ...over,
});
const theft = type({ id: 't1', name: 'Theft', kind: 'Other' });
const burglary = type({
  id: 't2',
  name: 'Burglary',
  pattern: 'Burglary',
  charges: [charge('c-home', 'Burglary of a habitation', '220'), charge('c-shop', 'Burglary of a building', '220')],
});
const vandalism = type({ id: 't3', name: 'Vandalism', pattern: 'Vandalism' });
const assault = type({ id: 't4', name: 'Assault', pattern: 'Assault', kind: 'Threat' });
const other = type({ id: 't5', name: 'Other information report', pattern: 'Information', group: 'Other' });

const item = (value: string, label: string) => ({ id: `id-${value}`, value, label, isActive: true });
const picklists: Record<string, unknown[]> = {
  NameInvolvementRole: [
    item('Victim', 'Victim'),
    item('ReportingParty', 'Reporting Party / Complainant'),
    item('Suspect', 'Suspect'),
  ],
  PropertyDescription: [
    item('06', 'Clothes/Furs'),
    item('29', 'Structures-Single Occupancy Dwellings'),
    item('37', 'Trucks'),
  ],
  PropertyInvolvementRole: [item('7', 'Stolen'), item('5', 'Recovered'), item('4', 'Damaged')],
};
const list = (codes: [string, string][]) => ({ codes: codes.map(([code, meaning]) => ({ code, meaning })) });
const codeLists = {
  attemptedCompleted: list([
    ['A', 'Attempted'],
    ['C', 'Completed'],
  ]),
  locationType: list([
    ['14', 'Hotel/Motel/Etc.'],
    ['20', 'Residence/Home'],
    ['58', 'Cyberspace'],
  ]),
  methodOfEntry: list([
    ['F', 'Force'],
    ['N', 'No Force'],
  ]),
  biasMotivation: list([['88', 'None']]),
  offenderSuspectedOfUsing: list([['N', 'Not Applicable']]),
  victimType: list([
    ['B', 'Business'],
    ['G', 'Government'],
    ['I', 'Individual'],
  ]),
  offenses: [
    { code: '220', name: 'Burglary/Breaking & Entering' },
    { code: '290', name: 'Destruction/Damage/Vandalism of Property' },
    { code: '23H', name: 'All Other Larceny' },
  ],
  rules: { cyberspaceLocationType: '58', organizationVictimTypes: ['B', 'G'] },
};
interface Body {
  entryTypeId: string;
  chargeIds: string[];
  people: { ref: string; new?: Record<string, unknown> | null }[];
  offenses: { offenseCode: string; details: Record<string, unknown> }[];
  property: {
    new: { details: Record<string, unknown> };
    roles: { roleId: string; facts: Record<string, unknown> }[];
  }[];
  victims: { personRef: string; details: { victimType: string; offenseCodes: string[] } }[];
  filledAnswers: { answer: string; value: string; kind: string }[];
}
const sent: Body[] = [];
const saved = { id: 'i1', recordNumber: 10101, details: { incidentNum: '26-004600', description: '' } };
const answer = (data: unknown) => Promise.resolve({ data });
const familyViolence = {
  timeZoneId: 'America/Chicago',
  asksByStateLaw: false,
  asksLethality: false,
  choices: emptySection().choices,
  law: null,
  signRelationships: [],
  assaultMilitaryLaw: null,
};
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init?: { params?: { path?: { type?: string } } }) => {
      if (path === '/api/v1/entry-types/for-entry')
        return answer({ types: [theft, burglary, vandalism, assault, other] });
      if (path === '/api/v1/nibrs/code-lists') return answer(codeLists);
      if (path === '/api/v1/incidents/family-violence/for-entry') return answer(familyViolence);
      if (path === '/api/v1/incidents/{id}') return answer(saved);
      if (path === '/api/v1/locations/{id}') return motelRead.then((data) => ({ data }));
      if (path.startsWith('/api/v1/picklists')) return answer(picklists[init?.params?.path?.type ?? ''] ?? []);
      return answer([]);
    },
    POST: async (path: string, init: { body: Body }) => {
      if (path === '/api/v1/incidents/start') {
        sent.push(structuredClone(init.body));
        return { data: { incident: saved, recordNumber: 10101, linked: [] } };
      }
      if (path === '/api/v1/locations/search') return answer({ items: [motel] });
      return answer({ items: [] });
    },
  },
}));
const motel = {
  id: 'loc-1',
  recordNumber: 4,
  kind: 'NamedPlace',
  streetLine: 'Kestrel Motel, 1400 Kestrel Ave',
  streets: '1400 Kestrel Ave',
  premiseTypeCode: '14',
};
let motelRead: Promise<unknown> = Promise.resolve(motel);
const { EntryScreen } = await import('./EntryScreen');

const mount = (typeId: string) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <EntryScreen typeId={typeId} />
    </QueryClientProvider>,
  );
const user = userEvent.setup();
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const choose = async (question: string | RegExp, option: string | RegExp) =>
  user.click(within(await screen.findByRole('radiogroup', { name: question })).getByRole('radio', { name: option }));
const block = () => within(screen.getByRole('region', { name: 'For the state report' }));
const saveDraft = async () => {
  await user.click(button(/^Save as draft/));
  await waitFor(() => expect(sent).toHaveLength(1));
  return sent[0] as Body;
};
const changeTo = async (name: string) => {
  await user.click(button('Change type'));
  await user.click(await screen.findByRole('button', { name: new RegExp(`^${name}`) }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
};
const addItem = async (kind: string, value = '') => {
  await user.click(await screen.findByRole('button', { name: /Kind of (item|thing)/ }));
  await user.click(await screen.findByRole('option', { name: kind }));
  if (value) await user.type(screen.getByRole('textbox', { name: /in dollars/ }), value);
  await user.click(button('Add the item'));
};

beforeEach(() => {
  sent.length = 0;
  lacking = [];
});

describe('the burglary page', () => {
  it('asks whether they got in and how, and files one burglary with what was taken, a truck among it', async () => {
    const { container } = mount('t2');
    expect(await screen.findByRole('group', { name: /Last seen fine/ })).toBeInTheDocument();
    expect(await block().findByText('Burglary/Breaking & Entering (220)')).toBeInTheDocument();
    // The offense's outcome and the method both wait for the same question.
    expect(block().getAllByText(/Did they get in\?/)).toHaveLength(2);
    expect(screen.queryByRole('radiogroup', { name: 'How did they get in?' })).not.toBeInTheDocument();

    await choose('Did they get in?', 'Yes');
    await choose('How did they get in?', /^By force/);
    await choose('Kind of place', 'Home, or its garage or shed');
    await choose('Was anything taken?', 'Yes');
    await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
    expect(screen.queryByRole('option', { name: /Structures/ })).not.toBeInTheDocument();
    await user.click(await screen.findByRole('option', { name: 'Trucks' }));
    // A vehicle's VIN goes on its own record.
    expect(screen.queryByRole('textbox', { name: /Serial number/ })).not.toBeInTheDocument();
    expect(screen.getByText(/plate and VIN go on the vehicle’s own record/)).toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: 'Make' }), 'Ford');
    await user.click(button('Add the item'));
    expect((await axe(container)).violations).toEqual([]);

    const body = await saveDraft();
    expect(body.offenses).toEqual([
      expect.objectContaining({
        offenseCode: '220',
        propertyLoss: null,
        details: expect.objectContaining({
          attemptedCompleted: 'C',
          methodOfEntry: 'F',
          locationType: '20',
        }) as unknown,
      }),
    ]);
    expect(body.property).toEqual([
      expect.objectContaining({
        new: expect.objectContaining({
          details: expect.objectContaining({ propertyDescriptionCode: '37', make: 'Ford' }) as unknown,
        }) as unknown,
        roles: [expect.objectContaining({ roleId: 'id-7' })],
      }),
    ]);
    expect(body.filledAnswers).toContainEqual(
      expect.objectContaining({ answer: '11', value: 'F', kind: 'FromEntries' }),
    );
    // Two charges are a list to choose from: neither goes on by itself.
    expect(body.chargeIds).toEqual([]);
  });

  it('asks about force and nothing taken where they did not get in, and keeps an item listed before', async () => {
    mount('t2');
    await choose('Was anything taken?', 'Yes');
    await addItem('Clothes/Furs');
    await choose('Did they get in?', 'No');
    expect(screen.queryByRole('radiogroup', { name: 'Was anything taken?' })).not.toBeInTheDocument();
    expect(
      screen.getByText('The item listed before will not be saved. Answer Yes to “Did they get in?” to keep it.'),
    ).toBeInTheDocument();
    await choose('Did they use force?', 'Yes');
    expect(block().getByText('Force (F)')).toBeInTheDocument();
    expect(block().getByText('Nothing taken: None (1)')).toBeInTheDocument();
    const body = await saveDraft();
    expect(body.property).toEqual([]);
    expect(body.offenses[0]).toMatchObject({
      propertyLoss: '1',
      details: { attemptedCompleted: 'A', methodOfEntry: 'F' },
    });
  });

  it('waits for the number of rooms at a hotel before it is submitted, and not before a draft', async () => {
    mount('t2');
    await choose('Did they get in?', 'Yes');
    await choose('Kind of place', 'Hotel or motel room');
    await user.click(button('Save and submit'));
    const rooms = await screen.findByRole('textbox', { name: /How many rooms or units did they enter\?/ });
    await waitFor(() => expect(rooms).toHaveFocus());
    expect(rooms).toHaveAccessibleDescription(/Answer this before the report is submitted\./);
    expect(sent).toHaveLength(0);
    await user.type(rooms, '0x12');
    expect(rooms).toHaveValue('12');
    const body = await saveDraft();
    expect(body.offenses[0]?.details).toMatchObject({ locationType: '14', premisesEntered: 12 });
    expect(body.filledAnswers.map((f) => f.answer)).not.toContain('10');
  });

  it('asks for the rooms of a motel on file whose record is still being read at the submit', async () => {
    let arrive: (data: unknown) => void = () => undefined;
    motelRead = new Promise((resolve) => (arrive = resolve));
    try {
      mount('t2');
      await choose('Did they get in?', 'Yes');
      await user.type(screen.getByRole('combobox', { name: 'Location' }), '1400');
      await user.click(await screen.findByRole('option', { name: /1400 Kestrel/ }));
      await user.click(button('Save and submit'));
      expect(button('Saving…')).toBeDisabled();
      arrive(motel);
      const rooms = await screen.findByRole('textbox', { name: /How many rooms or units did they enter\?/ });
      await waitFor(() => expect(rooms).toHaveFocus());
      expect(button('Save and submit')).toBeEnabled();
      expect(sent).toHaveLength(0);
    } finally {
      motelRead = Promise.resolve(motel);
    }
  });
});

describe('the vandalism page', () => {
  it('lists what was damaged with its cost, and files 290 with the loss Damaged', async () => {
    const { container } = mount('t3');
    expect(await screen.findByRole('heading', { name: 'What was damaged' })).toBeInTheDocument();
    expect(screen.queryByRole('radiogroup', { name: /taken|get away/ })).not.toBeInTheDocument();
    expect(block().getByText('List what was damaged, above.')).toBeInTheDocument();
    // The fields stand open, and hold nothing while nothing is typed in them.
    expect(screen.queryByRole('button', { name: 'Don’t add this item' })).not.toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: /Kind of thing/ }));
    await user.click(await screen.findByRole('option', { name: /Structures/ }));
    expect(screen.queryByRole('textbox', { name: 'Make' })).not.toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: 'Cost to repair or replace, in dollars' }), '450');
    await user.click(button('Add the item'));
    expect(screen.queryByRole('checkbox', { name: 'It has been recovered' })).not.toBeInTheDocument();
    expect(block().getByText('Completed (C)')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    const body = await saveDraft();
    expect(body.offenses.map((o) => [o.offenseCode, o.details.attemptedCompleted])).toEqual([['290', 'C']]);
    expect(body.property).toEqual([
      expect.objectContaining({
        roles: [expect.objectContaining({ roleId: 'id-4', facts: expect.objectContaining({ value: 450 }) as unknown })],
      }),
    ]);
  });

  it('saves a draft with nothing listed, and opens the fields again once the last item is off', async () => {
    mount('t3');
    await addItem('Trucks');
    await user.click(button(/^Take off/));
    const kind = await screen.findByRole('button', { name: /Kind of thing/ });
    await waitFor(() => expect(kind).toHaveFocus());
    const body = await saveDraft();
    expect(body.property).toEqual([]);
    expect(body.offenses[0]?.details.attemptedCompleted).toBeNull();
  });

  it('holds the save for something half typed, and lets it be thrown away', async () => {
    mount('t3');
    await user.type(await screen.findByRole('textbox', { name: /in dollars/ }), '45');
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText(/this item is not on the report/)).toBeInTheDocument();
    expect(sent).toHaveLength(0);
    await user.click(button('Don’t add this item'));
    expect(screen.getByRole('textbox', { name: /in dollars/ })).toHaveValue('');
    expect((await saveDraft()).property).toEqual([]);
  });

  it('keeps the serial number’s field under the cursor while a vehicle’s is emptied', async () => {
    mount('t3');
    await user.type(await screen.findByRole('textbox', { name: /Serial number/ }), 'AB12');
    await addItem('Trucks');
    expect(screen.getByText(/VIN goes on the vehicle’s own record, after the first save/)).toBeInTheDocument();
    const serial = screen.getByRole('textbox', { name: /Serial number/ });
    await user.clear(serial);
    expect(serial).toBeInTheDocument();
    expect(serial).toHaveFocus();
    await user.click(button('Add the item'));
    expect(screen.getByRole('list', { name: 'What was damaged' })).toHaveTextContent('Trucks');
  });

  it('does not send somebody who may not list property to list what was damaged', async () => {
    lacking = [Permissions.propertyWrite];
    mount('t3');
    const state = await screen.findByRole('region', { name: 'For the state report' });
    expect(await within(state).findByText('Your roles don’t let you list what was damaged.')).toBeInTheDocument();
    expect(screen.queryByText('List what was damaged, above.')).not.toBeInTheDocument();
    expect(button(/^Change\s*attempted or completed/)).toBeInTheDocument();
  });

  it('takes the officer’s own "attempted" where nothing was damaged', async () => {
    mount('t3');
    await user.click(await screen.findByRole('button', { name: /^Change\s*attempted or completed/ }));
    await user.click(await screen.findByRole('button', { name: /^Attempted or completed|Attempted or completed$/ }));
    await user.click(await screen.findByRole('option', { name: /^Attempted \(A\)/ }));
    expect((await saveDraft()).offenses[0]?.details.attemptedCompleted).toBe('A');
  });
});

describe('"Change type" between the crimes', () => {
  it('keeps what was taken apart from what was damaged, and says what the type does not save', async () => {
    mount('t2');
    await choose('Did they get in?', 'Yes');
    await choose('Was anything taken?', 'Yes');
    await addItem('Clothes/Furs', '80');
    await changeTo('Vandalism');
    expect(screen.queryByRole('list', { name: /What was (taken|damaged)/ })).not.toBeInTheDocument();
    expect(screen.getByText(/what was taken, is kept on this page, and is not saved/)).toBeInTheDocument();
    expect(screen.getByText(/how they got in is kept on this page/)).toBeInTheDocument();
    await addItem('Trucks', '300');
    await changeTo('Theft');
    expect(screen.getByText(/^What was damaged is kept on this page/)).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'What was taken' })).toHaveTextContent('Clothes/Furs');
    await changeTo('Assault');
    expect(screen.getByText(/^What was damaged is kept on this page/)).toBeInTheDocument();
    await changeTo('Vandalism');
    const body = await saveDraft();
    expect(body.property.map((p) => [p.new.details.propertyDescriptionCode, p.roles[0]?.roleId])).toEqual([
      ['37', 'id-4'],
    ]);
    expect(body.offenses.map((o) => o.offenseCode)).toEqual(['290']);
    expect(body.offenses[0]?.details).not.toHaveProperty('methodOfEntry');
  });

  it('says nothing of the other list’s half-typed item, nor of what was wrong with it', async () => {
    mount('t2');
    await choose('Did they get in?', 'Yes');
    await choose('Was anything taken?', 'Yes');
    await addItem('Clothes/Furs', '80.50');
    expect(screen.getByText(/whole dollars, with no cents/)).toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText(/this item is not on the report/)).toBeInTheDocument();
    await changeTo('Vandalism');
    expect(screen.queryByText(/whole dollars, with no cents/)).not.toBeInTheDocument();
    expect(screen.queryByText(/this item is not on the report/)).not.toBeInTheDocument();
    await changeTo('Burglary');
    expect(screen.getByRole('textbox', { name: /in dollars/ })).toHaveValue('80.50');
  });

  it('says of a half-typed item that a type with no crime does not save it', async () => {
    mount('t3');
    await user.type(await screen.findByRole('textbox', { name: /in dollars/ }), '45');
    await changeTo('Other information report');
    expect(screen.getByText(/What was taken or damaged .* are not saved with this type of report/)).toBeInTheDocument();
    expect((await saveDraft()).property).toBeUndefined();
  });

  it('asks again what kind of item a half-typed truck is on a theft, which has none on its list', async () => {
    mount('t2');
    await choose('Was anything taken?', 'Yes');
    await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
    await user.click(await screen.findByRole('option', { name: 'Trucks' }));
    await changeTo('Theft');
    // No kind is shown, so nothing is said of a vehicle, and the field a vehicle does without is asked.
    expect(screen.queryByText(/plate and VIN go on the vehicle’s own record/)).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Serial number/ })).toBeInTheDocument();
    await user.click(button('Add the item'));
    expect(screen.getByText('Choose what kind of item it is.')).toBeInTheDocument();
    expect(screen.queryByRole('list', { name: 'What was taken' })).not.toBeInTheDocument();
  });

  it('says of a truck taken in a burglary that a theft does not take it', async () => {
    mount('t2');
    await choose('Was anything taken?', 'Yes');
    await addItem('Trucks');
    expect(screen.queryByText(/The state report takes no item of this kind/)).not.toBeInTheDocument();
    await changeTo('Theft');
    expect(screen.getByText(/takes no item of this kind in this kind of theft/)).toBeInTheDocument();
  });
});
