// The vehicle burglary page (roadmap 4.13, entry by type, "Vehicle burglary", E12 to E18): what fills.ts and sentences.ts
// cannot reach. The questions and the block on one page, what the one save sends and lists as filled in, an answer the
// officer changes, the two holds of "Save and submit" (bias, and sentences alone), and an item typed in and not added.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

const navigate = vi.fn(() => Promise.resolve());
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
  Navigate: ({ to }: { to: string }) => <p>Sent to {to}</p>,
  useNavigate: () => navigate,
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('../../../auth/session', async (original) => ({
  ...(await original<typeof import('../../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: () => true,
}));
let nibrsReportsCargoTheft = true;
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
      nibrsReportsCargoTheft,
    },
  }),
}));

const burglary = {
  id: 't2',
  name: 'Vehicle burglary',
  hint: '',
  group: 'Crime',
  pattern: 'VehicleBurglary',
  putsChargeOn: false,
  sentencesStartNarrative: true,
  charges: [] as unknown[],
};
const item = (value: string, label: string) => ({ id: `id-${value}`, value, label, isActive: true });
const picklists: Record<string, unknown[]> = {
  NameInvolvementRole: [
    item('Victim', 'Victim'),
    item('ReportingParty', 'Reporting Party / Complainant'),
    item('Suspect', 'Suspect'),
    item('Witness', 'Witness'),
  ],
  PropertyDescription: [item('07', 'Computer Hardware/Software'), item('38', 'Vehicle Parts/Accessories')],
  PropertyInvolvementRole: [item('7', 'Stolen'), item('5', 'Recovered')],
};
const list = (codes: [string, string][]) => ({ codes: codes.map(([code, meaning]) => ({ code, meaning })) });
const codeLists = {
  attemptedCompleted: list([
    ['A', 'Attempted'],
    ['C', 'Completed'],
  ]),
  locationType: list([
    ['13', 'Highway/Road/Alley/Street/Sidewalk'],
    ['18', 'Parking/Drop Lot/Garage'],
    ['20', 'Residence/Home'],
    ['58', 'Cyberspace'],
  ]),
  biasMotivation: list([
    ['12', 'Anti-Black or African American'],
    ['88', 'None'],
    ['99', 'Unknown'],
  ]),
  offenderSuspectedOfUsing: list([
    ['A', 'Alcohol'],
    ['C', 'Computer Equipment'],
    ['D', 'Drugs/Narcotics'],
    ['N', 'Not Applicable'],
  ]),
  offenses: [
    { code: '23F', name: 'Theft From Motor Vehicle' },
    { code: '23G', name: 'Theft of Motor Vehicle Parts or Accessories' },
  ],
  rules: { cyberspaceLocationType: '58' },
};
const saved = { id: 'i1', recordNumber: 10101, details: { incidentNum: '26-004600', description: '' } };
interface Listed {
  answer: string;
  ref: string | null;
  value: string;
  kind: string;
}
interface Body {
  people: { ref: string; roles: { roleId: string }[] }[];
  property: { new: { details: Record<string, unknown> }; roles: { roleId: string; facts: unknown }[] }[];
  offenses: { ref: string; offenseCode: string; details: Record<string, unknown>; propertyLoss: string | null }[];
  victims: { personRef: string; details: { victimType: string; offenseCodes: string[] } }[];
  offenders: unknown[];
  unknownOffender: boolean;
  cargoTheft: boolean | null;
  filledAnswers: Listed[];
  narrative: { content: string } | null;
}
const sent: Body[] = [];
const secondSent = vi.fn();
const answer = (data: unknown) => Promise.resolve({ data });
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init?: { params?: { path?: { type?: string } } }) => {
      if (path === '/api/v1/entry-types/for-entry') return answer({ types: [burglary] });
      if (path === '/api/v1/incidents/{id}') return answer(saved);
      if (path === '/api/v1/nibrs/code-lists') return answer(codeLists);
      if (path.startsWith('/api/v1/picklists')) return answer(picklists[init?.params?.path?.type ?? ''] ?? []);
      return answer([]);
    },
    POST: (path: string, init: { body: Body }) => {
      if (path === '/api/v1/incidents/start') {
        sent.push(structuredClone(init.body));
        return answer({ incident: saved, recordNumber: 10101, linked: [] });
      }
      if (path === '/api/v1/names/search') return answer({ items: [] });
      secondSent(path, init.body);
      return answer({});
    },
  },
}));
const { EntryScreen } = await import('./EntryScreen');

const mount = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <EntryScreen typeId="t2" />
    </QueryClientProvider>,
  );
const user = userEvent.setup();
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const choose = async (question: string | RegExp, option: string) =>
  user.click(within(await screen.findByRole('radiogroup', { name: question })).getByRole('radio', { name: option }));
const block = () => within(screen.getByRole('region', { name: 'For the state report' }));
const listed = (body: Body | undefined) => (body?.filledAnswers ?? []).map((f) => `${f.answer}=${f.value} ${f.kind}`);

/** The owner, who reported it, by the one press the page offers. */
async function addVictim() {
  await user.click(await screen.findByRole('button', { name: 'Add a person who is not on file' }));
  await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Rivera');
  await user.type(screen.getByRole('textbox', { name: 'First name' }), 'Ana');
  await user.click(button('Add to the report'));
  await user.click(await screen.findByRole('button', { name: /^Victim, and reported it/ }));
}
async function addLaptop() {
  await choose('Was anything taken?', 'Yes');
  await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
  await user.click(await screen.findByRole('option', { name: 'Computer Hardware/Software' }));
  await user.type(screen.getByRole('textbox', { name: 'Make' }), 'Dell');
  await user.type(screen.getByRole('textbox', { name: /^Value/ }), '900');
  await user.click(button('Add the item'));
}

beforeEach(() => {
  nibrsReportsCargoTheft = true;
  sent.length = 0;
  navigate.mockClear();
  secondSent.mockClear();
});

describe('the vehicle burglary page', () => {
  it('asks in the pattern’s words and has no accessibility finding with the block filled in', async () => {
    const { container } = mount();
    expect(await screen.findByRole('group', { name: /Last seen fine/ })).toBeInTheDocument();
    expect(screen.getByRole('group', { name: /^Found/ })).toBeInTheDocument();
    await addVictim();
    await choose('Kind of place', 'Parking lot or garage');
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await addLaptop();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('saves a theft from a car in one request, and lists what it filled in with the value sent beside it', async () => {
    mount();
    await addVictim();
    await choose('Kind of place', 'Parking lot or garage');
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await addLaptop();

    expect(block().getByText('Theft From Motor Vehicle (23F)')).toBeInTheDocument();
    expect(block().getByText('Completed (C)')).toBeInTheDocument();
    expect(block().getByText('Parking/Drop Lot/Garage (18)')).toBeInTheDocument();
    expect(block().getByText('Unknown: nobody saw anyone (00)')).toBeInTheDocument();
    expect(block().getByText('Not a cargo theft (N)')).toBeInTheDocument();
    expect(block().getAllByText('usual answer, check it')).toHaveLength(2);

    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    const body = sent[0];
    expect(body?.offenses).toEqual([
      {
        ref: 'offense-23F',
        offenseCode: '23F',
        details: { attemptedCompleted: 'C', locationType: '18', offenderSuspectedOfUsing: ['N'], biasMotivations: [] },
        propertyLoss: null,
      },
    ]);
    expect(body?.property).toHaveLength(1);
    expect(body?.property[0]?.new.details).toMatchObject({
      propertyDescriptionCode: '07',
      make: 'Dell',
      isIdentifiable: false,
    });
    expect(body?.property[0]?.roles).toEqual([{ roleId: 'id-7', facts: { value: 900, isValueUnknown: false } }]);
    expect(body?.people[0]?.roles.map((r) => r.roleId)).toEqual(['id-Victim', 'id-ReportingParty']);
    expect(body?.victims).toEqual([
      {
        ref: `victim-${body?.people[0]?.ref}`,
        personRef: body?.people[0]?.ref,
        details: { victimType: 'I', offenseCodes: ['23F'] },
      },
    ]);
    expect(body?.unknownOffender).toBe(true);
    expect(body?.offenders).toEqual([]);
    expect(body?.cargoTheft).toBe(false);
    expect(listed(body).sort()).toEqual(
      [
        'offense=23F FromEntries',
        '7=C FromEntries',
        '9=18 FromEntries',
        '8=N Usual',
        '24=23F FromEntries',
        '25=I FromEntries',
        '36=00 FromEntries',
        '2A=N Usual',
      ].sort(),
    );
    // The sentences alone are not a narrative.
    expect(body?.narrative).toBeNull();
  });

  it('files the parts offense for what was attached, and both when both kinds were taken', async () => {
    mount();
    await addLaptop();
    await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
    await user.click(await screen.findByRole('option', { name: 'Vehicle Parts/Accessories' }));
    // Answered ahead as Yes for vehicle parts; the officer can change it.
    const attached = within(screen.getByRole('radiogroup', { name: 'Was it attached to the car?' }));
    expect(attached.getByRole('radio', { name: 'Yes' })).toBeChecked();
    await user.click(button('Add the item'));
    expect(block().getByText('Theft of Motor Vehicle Parts or Accessories (23G)')).toBeInTheDocument();

    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.offenses.map((o) => o.offenseCode)).toEqual(['23F', '23G']);
    expect(sent[0]?.property).toHaveLength(2);
  });

  it('files an attempt with loss None when nothing was taken, and sends no item', async () => {
    mount();
    await choose('Was anything taken?', 'No');
    expect(block().getByText('Attempted (A)')).toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.offenses[0]).toMatchObject({ details: { attemptedCompleted: 'A' }, propertyLoss: '1' });
    expect(sent[0]?.property).toEqual([]);
    expect(listed(sent[0])).toEqual(expect.arrayContaining(['7=A FromEntries', '14=1 FromEntries']));
  });

  it('takes an answer the officer changes off the list, also when it is changed back', async () => {
    mount();
    await addLaptop();
    await user.click(block().getByRole('button', { name: /^Change\s*attempted or completed/ }));
    await user.click(block().getByRole('button', { name: /Attempted or completed/ }));
    await user.click(await screen.findByRole('option', { name: 'Attempted (A)' }));
    expect(block().getByText('your answer')).toBeInTheDocument();
    await user.click(block().getByRole('button', { name: /Attempted or completed/ }));
    await user.click(await screen.findByRole('option', { name: 'Completed (C)' }));
    expect(block().getByText('your answer')).toBeInTheDocument();

    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.offenses[0]?.details.attemptedCompleted).toBe('C');
    expect(listed(sent[0]).some((f) => f.startsWith('7='))).toBe(false);
  });

  it('fills in nothing about cargo theft where the agency does not report it', async () => {
    nibrsReportsCargoTheft = false;
    mount();
    await addLaptop();
    expect(block().queryByText(/cargo theft/i)).not.toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.cargoTheft).toBeNull();
    expect(listed(sent[0]).some((f) => f.startsWith('2A'))).toBe(false);
  });

  it('asks what a suspect had been using where someone was seen, and fills in neither that nor the unknown offender', async () => {
    mount();
    await choose('Do we know who did it?', 'Someone was seen, but we don’t know who');
    await user.click(block().getByRole('checkbox', { name: 'Alcohol (A)' }));
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.unknownOffender).toBe(false);
    expect(sent[0]?.offenses[0]?.details.offenderSuspectedOfUsing).toEqual(['A']);
    expect(listed(sent[0]).some((f) => f.startsWith('8=') || f.startsWith('36='))).toBe(false);
  });
});

describe('“Save and submit” on the vehicle burglary page', () => {
  it('waits for the bias answer, which a draft does not, and then for the officer’s own words', async () => {
    mount();
    await addVictim();
    await addLaptop();
    await choose('Do we know who did it?', 'Nobody saw anyone');
    const narrative = screen.getByRole('textbox', { name: /What you saw and did/ });
    expect(narrative).toHaveValue('No suspect was seen.');

    await user.click(button('Save and submit'));
    expect(await screen.findByText('Answer this before the report is submitted.')).toBeInTheDocument();
    expect(sent).toHaveLength(0);

    await choose('Any sign the victim was chosen out of bias?', 'No');
    await user.click(button('Save and submit'));
    expect(await screen.findByText(/^Add what you saw and did\./)).toBeInTheDocument();
    expect(sent).toHaveLength(0);

    await user.type(narrative, ' I photographed the broken window.');
    await user.click(button('Save and submit'));
    await waitFor(() => expect(secondSent).toHaveBeenCalledTimes(1));
    expect(sent).toHaveLength(1);
    expect(sent[0]?.offenses[0]?.details.biasMotivations).toEqual(['88']);
    expect(listed(sent[0]).some((f) => f.startsWith('8A'))).toBe(false);
    expect(sent[0]?.narrative?.content).toBe('No suspect was seen. I photographed the broken window.');
  });
});

describe('the sentences', () => {
  it('follow the entries until the first keystroke, and never after it', async () => {
    mount();
    const narrative = await screen.findByRole('textbox', { name: /What you saw and did/ });
    await choose('Do we know who did it?', 'Nobody saw anyone');
    expect(narrative).toHaveValue('No suspect was seen.');
    await choose('Do we know who did it?', 'Someone was seen, but we don’t know who');
    expect(narrative).toHaveValue('A person who was not identified was seen.');

    await user.type(narrative, ' He ran north.');
    await choose('Do we know who did it?', 'Nobody saw anyone');
    expect(narrative).toHaveValue('A person who was not identified was seen. He ran north.');
    expect(screen.getByText(/What you entered changed after these sentences were written/)).toBeInTheDocument();
  });
});

describe('an item typed in and not added', () => {
  it('holds the save, with the reason, until it is added or put away', async () => {
    mount();
    await choose('Was anything taken?', 'Yes');
    await user.type(await screen.findByRole('textbox', { name: 'Make' }), 'Dell');
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText(/this item is not on the report/)).toBeInTheDocument();
    expect(sent).toHaveLength(0);

    await user.click(button('Don’t add this item'));
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.property).toEqual([]);
  });
});
