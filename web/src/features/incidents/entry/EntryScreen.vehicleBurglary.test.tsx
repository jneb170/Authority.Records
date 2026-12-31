// The vehicle burglary page (roadmap 4.13, entry by type, "Vehicle burglary", E12 to E18): what fills.ts and sentences.ts
// cannot reach. The questions and the block on one page, what the one save sends and lists as filled in, an answer the
// officer changes, the two holds of "Save and submit" (bias, and sentences alone), an item typed in and not added, and
// an item's serial number with the duplicate question that can come back for it.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';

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
  hasPermission: (_: unknown, permission: string) => !withheld.includes(permission),
}));
let withheld: string[] = [];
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
/** The agency's charges, as the picker's search returns them: one of this page's offenses and one of another. */
const catalog = [
  {
    id: 'c-theft',
    offenseName: 'THEFT PROP >=$100<$750',
    readableName: 'Theft $100 to $750',
    nibrsCandidateCodes: '23F,23H',
    ucrCode: '23H',
  },
  {
    id: 'c-mischief',
    offenseName: 'CRIMINAL MISCHIEF >=$100<$750',
    readableName: 'Criminal mischief $100 to $750',
    nibrsCandidateCodes: '290',
    ucrCode: '290',
  },
].map((c) => ({ ...c, isActive: true, statuteCitation: null, levelLabel: 'Misdemeanor B', effectiveTo: null }));
const saved = { id: 'i1', recordNumber: 10101, details: { incidentNum: '26-004600', description: '' } };
interface Listed {
  answer: string;
  ref: string | null;
  value: string;
  kind: string;
}
interface Body {
  people: { ref: string; roles: { roleId: string }[] }[];
  property: {
    ref: string;
    new?: {
      details: Record<string, unknown>;
      reviewedMatchItemIds: string[] | null;
      notDuplicateReason: string | null;
    };
    propertyItemId?: string;
    roles: { roleId: string; facts: unknown }[];
    differentFromRefs: string[];
  }[];
  offenses: { ref: string; offenseCode: string; details: Record<string, unknown>; propertyLoss: string | null }[];
  victims: { personRef: string; details: { victimType: string; offenseCodes: string[] } }[];
  offenders: unknown[];
  unknownOffender: boolean;
  cargoTheft: boolean | null;
  filledAnswers: Listed[];
  narrative: { content: string } | null;
}
const sent: Body[] = [];
/** What the save answers next, in order; with none left, the report is saved. */
let answers: ((body: Body) => unknown)[] = [];
const secondSent = vi.fn();
const parkingGarage = {
  id: 'loc-1',
  recordNumber: 4,
  kind: 'NamedPlace',
  streetLine: 'Rosa Diaz garage, 1400 Kestrel Ave',
  streets: '1400 Kestrel Ave',
  premiseTypeCode: '18',
};
/** The chosen place's own record, which a test can hold back. */
let placeRead: Promise<unknown> = Promise.resolve(parkingGarage);
const answer = (data: unknown) => Promise.resolve({ data });
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init?: { params?: { path?: { type?: string } } }) => {
      if (path === '/api/v1/entry-types/for-entry') return answer({ types: [burglary] });
      if (path === '/api/v1/incidents/{id}') return answer(saved);
      if (path === '/api/v1/locations/{id}') return placeRead.then((data) => ({ data }));
      if (path === '/api/v1/nibrs/code-lists') return answer(codeLists);
      if (path === '/api/v1/charges') return answer(catalog);
      if (path.startsWith('/api/v1/picklists')) return answer(picklists[init?.params?.path?.type ?? ''] ?? []);
      return answer([]);
    },
    POST: async (path: string, init: { body: Body }) => {
      if (path === '/api/v1/incidents/start') {
        sent.push(structuredClone(init.body));
        const next = answers.shift() ?? (() => ({ incident: saved, recordNumber: 10101, linked: [] }));
        return { data: await Promise.resolve(next(init.body)) };
      }
      if (path === '/api/v1/names/search') return answer({ items: [] });
      if (path === '/api/v1/locations/search') return answer({ items: [parkingGarage] });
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
async function addLaptop(serial?: string, make = 'Dell') {
  await choose('Was anything taken?', 'Yes');
  const another = screen.queryByRole('button', { name: 'Another item' });
  if (another) await user.click(another);
  await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
  await user.click(await screen.findByRole('option', { name: 'Computer Hardware/Software' }));
  await user.type(screen.getByRole('textbox', { name: 'Make' }), make);
  await user.type(screen.getByRole('textbox', { name: /^Value/ }), '900');
  if (serial) await user.type(screen.getByRole('textbox', { name: /^Serial number/ }), serial);
  await user.click(button('Add the item'));
}
const refuse = (status: number, problem: Record<string, unknown>) => () => {
  throw new ApiProblem(status, { status, ...problem });
};
/** An item in the property index, as a duplicate question shows it: never with its numbers. */
const onFile = {
  propertyItemId: 'prop-9',
  recordNumber: 88,
  propertyDescriptionCode: '07',
  propertyDescriptionLabel: 'Computer Hardware/Software',
  make: 'Dell',
  model: 'Latitude 5440',
  score: 95,
  strength: 4,
  hasConflicts: false,
  evidence: [{ code: 'SameSerial', description: 'Same serial number', strength: 4 }],
  reportedStolenBy: null,
};
const itemQuestion = (ref: string | undefined, more: Record<string, unknown> = {}) => ({
  ref,
  matches: [],
  reasonRequired: false,
  reasonMissing: false,
  sameAsEntries: [],
  ...more,
});

beforeEach(() => {
  nibrsReportsCargoTheft = true;
  withheld = [];
  sent.length = 0;
  answers = [];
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
    expect(body?.property[0]?.new?.details).toMatchObject({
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
    // The empty fields are gone, and the button that opens them for a second item has the focus.
    expect(screen.queryByRole('textbox', { name: 'Make' })).not.toBeInTheDocument();
    await waitFor(() => expect(button('Another item')).toHaveFocus());
    await user.keyboard('{Enter}');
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

describe('alcohol, drugs or a computer', () => {
  it('is asked only once the officer has said that somebody was seen or is known', async () => {
    mount();
    await screen.findByText('Theft From Motor Vehicle (23F)');
    expect(screen.queryByRole('checkbox', { name: 'Alcohol (A)' })).not.toBeInTheDocument();
    await choose('Do we know who did it?', 'Nobody saw anyone');
    expect(screen.queryByRole('checkbox', { name: 'Alcohol (A)' })).not.toBeInTheDocument();
    await choose('Do we know who did it?', 'We know who');
    expect(screen.getByRole('checkbox', { name: 'Alcohol (A)' })).toBeInTheDocument();
  });

  it('stays an answer nobody chose where “Change” only opened it, and is the officer’s from the first box', async () => {
    mount();
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await user.click(block().getByRole('button', { name: /suspected of using$/ }));
    expect(await screen.findByRole('checkbox', { name: 'Not Applicable (N)' })).toBeChecked();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(listed(sent[0])).toContain('8=N Usual');
  });

  it('keeps every box ticked, also after boxes were ticked while nobody had been seen', async () => {
    mount();
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await user.click(block().getByRole('button', { name: /suspected of using$/ }));
    await user.click(await screen.findByRole('checkbox', { name: 'Computer Equipment (C)' }));
    expect(screen.getByRole('checkbox', { name: 'Not Applicable (N)' })).not.toBeChecked();
    await choose('Do we know who did it?', 'Someone was seen, but we don’t know who');
    await user.click(screen.getByRole('checkbox', { name: 'Alcohol (A)' }));
    await user.click(screen.getByRole('checkbox', { name: 'Drugs/Narcotics (D)' }));
    expect(screen.getByRole('checkbox', { name: 'Alcohol (A)' })).toBeChecked();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.offenses[0]?.details.offenderSuspectedOfUsing).toEqual(['C', 'A', 'D']);
    expect(listed(sent[0]).filter((f) => f.startsWith('8='))).toEqual([]);
  });
});

describe('alcohol, drugs or a computer, answered where someone was seen', () => {
  it('stays the officer’s when nobody saw anyone after all, and is filled in only once every box is off', async () => {
    mount();
    await choose('Do we know who did it?', 'Someone was seen, but we don’t know who');
    await user.click(await screen.findByRole('checkbox', { name: 'Alcohol (A)' }));
    await choose('Do we know who did it?', 'Nobody saw anyone');
    expect(screen.getByRole('checkbox', { name: 'Alcohol (A)' })).toBeChecked();
    expect(block().queryByText('Not suspected of using any (N)')).not.toBeInTheDocument();
    await choose('Do we know who did it?', 'We know who');
    await user.click(screen.getByRole('checkbox', { name: 'Alcohol (A)' }));
    await choose('Do we know who did it?', 'Nobody saw anyone');
    expect(block().getByText('Not suspected of using any (N)')).toBeInTheDocument();
  });
});

describe('a charge the type puts on that is of another offense', () => {
  it('fills in no offense, says so, and leaves nothing to answer about one', async () => {
    burglary.putsChargeOn = true;
    burglary.charges = [
      { id: 'c-1', name: 'Criminal mischief', statute: 'PC 28.03', level: 'MB', outsidePattern: true },
    ];
    try {
      mount();
      await addVictim();
      await addLaptop();
      expect(
        await screen.findByText(/is not a vehicle burglary for the state report\. No offense/),
      ).toBeInTheDocument();
      expect(block().getByText('None filled in.')).toBeInTheDocument();
      expect(screen.queryByRole('radiogroup', { name: /chosen out of bias/ })).not.toBeInTheDocument();
      await user.click(button(/^Save as draft/));
      await waitFor(() => expect(sent).toHaveLength(1));
      expect(sent[0]?.offenses).toEqual([]);
      expect(sent[0]?.victims).toEqual([]);
      expect(sent[0]?.property).toHaveLength(1);
      expect(listed(sent[0]).filter((f) => f.startsWith('offense'))).toEqual([]);
      // Taken off, the page is a vehicle burglary again.
      await user.click(button(/^Take off\s*Criminal mischief/));
      expect(block().getByText('Theft From Motor Vehicle (23F)')).toBeInTheDocument();
    } finally {
      burglary.putsChargeOn = false;
      burglary.charges = [];
    }
  });
});

describe('a charge the officer picks', () => {
  const pick = async (name: RegExp) => {
    const charges = screen.queryByRole('button', { name: /Charges$/ });
    if (charges) await user.click(charges);
    await user.type(await screen.findByRole('combobox', { name: 'Add an offense' }), 'mis');
    await user.click(await screen.findByRole('option', { name }));
  };

  it('alone and of another offense fills in none, and says that the answers given about it are not saved', async () => {
    mount();
    await addVictim();
    await pick(/^Criminal mischief/);
    expect(block().getByText('None filled in.')).toBeInTheDocument();
    expect(block().queryByText(/is not saved while it is so/)).not.toBeInTheDocument();
    await user.click(button(/^Remove\s*CRIMINAL MISCHIEF/));

    await choose('Any sign the victim was chosen out of bias?', 'No');
    await pick(/^Criminal mischief/);
    expect(await screen.findByText(/is not a vehicle burglary for the state report\. No offense/)).toBeInTheDocument();
    expect(block().getByText(/is not saved while it is so/)).toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.offenses).toEqual([]);
    expect(sent[0]?.victims).toEqual([]);
  });

  it('of another offense beside one of this page’s keeps the offense, the victim and the bias answer', async () => {
    mount();
    await addVictim();
    await choose('Any sign the victim was chosen out of bias?', 'No');
    await pick(/^Theft \$100/);
    await pick(/^Criminal mischief/);
    expect(
      await screen.findByText(/is not a vehicle burglary for the state report\. Add its offense/),
    ).toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.offenses.map((o) => o.offenseCode)).toEqual(['23F']);
    expect(sent[0]?.offenses[0]?.details.biasMotivations).toEqual(['88']);
    expect(sent[0]?.victims).toHaveLength(1);
  });
});

describe('answers that do not agree, or are not whole', () => {
  it('says that a suspect is left out of the state report where nobody saw anyone', async () => {
    mount();
    await user.click(await screen.findByRole('button', { name: 'Add a person who is not on file' }));
    await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Marsh');
    await user.click(button('Add to the report'));
    await user.click(await screen.findByRole('button', { name: /^Suspect/ }));
    await choose('Do we know who did it?', 'We know who');
    expect(block().queryByText(/The state report leaves them out/)).not.toBeInTheDocument();
    await choose('Do we know who did it?', 'Nobody saw anyone');
    expect(block().getByText(/^A person under Who has the role Suspect/)).toBeInTheDocument();
  });

  it('says that a bias of no kind yet is not in a draft', async () => {
    mount();
    await choose('Any sign the victim was chosen out of bias?', 'Yes');
    expect(screen.getByText('Until you choose one, a draft is saved without your Yes.')).toBeInTheDocument();
  });
});

describe('somebody who may not write every part', () => {
  it('is asked who did it and what was taken, and "Save and submit" saves, without people or a narrative', async () => {
    withheld = ['records.write'];
    mount();
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await choose('Was anything taken?', 'No');
    await choose('Any sign the victim was chosen out of bias?', 'No');
    expect(screen.queryByRole('button', { name: 'Add a person who is not on file' })).not.toBeInTheDocument();
    expect(block().getByText(/people are added once the report is saved/)).toBeInTheDocument();
    await user.click(button('Save and submit'));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.narrative).toBeNull();
    expect(sent[0]?.unknownOffender).toBe(true);
  });

  it.each(['property.read', 'property.write', 'records.write'])(
    'is offered no item without %s, which the save would refuse',
    async (permission) => {
      withheld = [permission];
      mount();
      await choose('Was anything taken?', 'Yes');
      expect(screen.getByText(/^Your roles don’t let you put property on a report/)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Kind of item/ })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Add an item' })).not.toBeInTheDocument();
      await user.click(button(/^Save as draft/));
      await waitFor(() => expect(sent).toHaveLength(1));
      expect(sent[0]?.property).toEqual([]);
      expect(listed(sent[0])).toContain('7=C FromEntries');
    },
  );
});

describe('the chosen place', () => {
  it('is waited for by the save, which files its own kind and not the answer given while it was read', async () => {
    let arrive: (data: unknown) => void = () => undefined;
    placeRead = new Promise((resolve) => (arrive = resolve));
    try {
      mount();
      await choose('Kind of place', 'Street');
      await user.type(screen.getByRole('combobox', { name: 'Location' }), '1400');
      await user.click(await screen.findByRole('option', { name: /1400 Kestrel/ }));
      await user.click(button(/^Save as draft/));
      expect(button('Saving…')).toBeDisabled();
      expect(sent).toHaveLength(0);
      arrive(parkingGarage);
      await waitFor(() => expect(sent).toHaveLength(1));
      expect(sent[0]?.offenses[0]?.details.locationType).toBe('18');
      expect(listed(sent[0])).toContain('9=18 FromEntries');
    } finally {
      placeRead = Promise.resolve(parkingGarage);
    }
  });

  it('is written in the sentences by its street, since its name can be a person’s', async () => {
    mount();
    await addVictim();
    await addLaptop();
    await user.type(screen.getByRole('combobox', { name: 'Location' }), '1400');
    await user.click(await screen.findByRole('option', { name: /1400 Kestrel/ }));
    const typeAt = async (name: string, date: string, time: string) => {
      fireEvent.change(screen.getByLabelText(`${name}, date`), { target: { value: date } });
      await user.type(screen.getByLabelText(new RegExp(`^${name}, time`)), time);
      await user.tab();
    };
    await typeAt('Last seen fine', '2026-12-23', '22:00');
    await typeAt('Found', '2026-12-24', '07:30');
    const narrative = screen.getByRole('textbox', { name: /What you saw and did/ });
    await waitFor(() =>
      expect((narrative as HTMLTextAreaElement).value).toContain('from a vehicle parked at 1400 Kestrel Ave between'),
    );
    expect((narrative as HTMLTextAreaElement).value).not.toContain('Diaz');
  });
});

describe('the focus', () => {
  it('stays on the page where the button pressed goes: a role given at one press, and “Change” on a usual answer', async () => {
    mount();
    await addVictim();
    await waitFor(() => expect(screen.getByRole('button', { name: /role of Rivera, Ana/i })).toHaveFocus());
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await user.click(block().getByRole('button', { name: /^Change\s*suspected of using/ }));
    await waitFor(() => expect(block().getByRole('group', { name: /^Had they been drinking/ })).toHaveFocus());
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

    // A "Yes" with no kind is not whole either: the focus goes to the kind, which has the reason.
    await choose('Any sign the victim was chosen out of bias?', 'Yes');
    await user.click(button('Save and submit'));
    const kind = await screen.findByRole('button', { name: /What kind of bias\?/ });
    await waitFor(() => expect(kind).toHaveFocus());
    expect(kind).toHaveAccessibleDescription(/Choose the kind of bias\./);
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

    // The officer's words taken out again: what is left is only what the page made, though an entry changed since.
    await user.type(narrative, `{Backspace>${' He ran north.'.length}/}`);
    expect(narrative).toHaveValue('A person who was not identified was seen.');
    expect(screen.getByText(/What you entered changed after these sentences were written/)).toBeInTheDocument();
    await choose('Any sign the victim was chosen out of bias?', 'No');
    await user.click(button('Save and submit'));
    expect(await screen.findByText(/^Add what you saw and did\./)).toBeInTheDocument();
    expect(sent).toHaveLength(0);
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.narrative).toBeNull();
  });

  it('never come back into a box the officer emptied, and say nothing where the officer’s words came first', async () => {
    mount();
    const narrative = await screen.findByRole('textbox', { name: /What you saw and did/ });
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await user.clear(narrative);
    await choose('Do we know who did it?', 'We know who');
    await choose('Do we know who did it?', 'Someone was seen, but we don’t know who');
    expect(narrative).toHaveValue('');
  });

  it('are not made over words typed first, which no note doubts', async () => {
    mount();
    const narrative = await screen.findByRole('textbox', { name: /What you saw and did/ });
    await user.type(narrative, 'I photographed the window.');
    await choose('Do we know who did it?', 'Nobody saw anyone');
    expect(narrative).toHaveValue('I photographed the window.');
    expect(screen.queryByText(/What you entered changed after/)).not.toBeInTheDocument();
  });
});

describe('a time that is refused', () => {
  it('is named as the page names it, in the summary and in what is wrong', async () => {
    mount();
    fireEvent.change(await screen.findByLabelText('Found, date'), { target: { value: '2026-11-26' } });
    const time = screen.getByLabelText(/^Found, time/);
    await user.type(time, '06:30');
    await user.tab();
    await user.click(button(/^Save as draft/));
    expect((await screen.findAllByText(/Enter “Last seen fine” before “Found”\./)).length).toBeGreaterThan(1);
    expect(document.body).not.toHaveTextContent(/occurred (from|to)/i);
    expect(sent).toHaveLength(0);
  });
});

describe('a person in a sentence', () => {
  it('is written first name first, as ruled, where they were typed on the page', async () => {
    mount();
    await user.click(await screen.findByRole('button', { name: 'Add a person who is not on file' }));
    await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Cole');
    await user.type(screen.getByRole('textbox', { name: 'First name' }), 'Sam');
    await user.click(button('Add to the report'));
    // The page's list keeps the last name first: it is a list of names.
    expect((await screen.findAllByText('Cole, Sam')).length).toBeGreaterThan(0);
    await user.click(await screen.findByRole('button', { name: /^Suspect/ }));
    await choose('Do we know who did it?', 'We know who');
    expect(screen.getByRole('textbox', { name: /What you saw and did/ })).toHaveValue(
      'Sam Cole was named as the suspect.',
    );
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

describe('an item', () => {
  it('half typed is kept over “No”, which says that it is not saved, and holds nothing', async () => {
    mount();
    await choose('Was anything taken?', 'Yes');
    await user.type(await screen.findByRole('textbox', { name: 'Make' }), 'Dell');
    await user.type(screen.getByRole('textbox', { name: /^Serial number/ }), '7HXQ2T3');
    await choose('Was anything taken?', 'No');
    expect(screen.getByText(/^The item you were typing will not be saved/)).toBeInTheDocument();
    await choose('Was anything taken?', 'Yes');
    expect(await screen.findByRole('textbox', { name: 'Make' })).toHaveValue('Dell');
    expect(screen.getByRole('textbox', { name: /^Serial number/ })).toHaveValue('7HXQ2T3');
    await choose('Was anything taken?', 'No');
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.property).toEqual([]);
  });

  it('that reads like another has its place on the list in its question and its button', async () => {
    mount();
    await addLaptop();
    expect(screen.getByRole('radiogroup', { name: 'Was it attached to the car? (Dell)' })).toBeInTheDocument();
    await addLaptop();
    for (const name of ['Dell, item 1', 'Dell, item 2']) {
      expect(screen.getByRole('radiogroup', { name: `Was it attached to the car? (${name})` })).toBeInTheDocument();
      expect(button(new RegExp(`^Take off\\s*${name}$`))).toBeInTheDocument();
    }
  });

  it('is not offered as a motor vehicle, which goes on the report as a vehicle', async () => {
    const kinds = picklists.PropertyDescription;
    picklists.PropertyDescription = [...(kinds ?? []), item('24', 'Other Motor Vehicles')];
    try {
      mount();
      await choose('Was anything taken?', 'Yes');
      await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
      expect(await screen.findByRole('option', { name: 'Computer Hardware/Software' })).toBeInTheDocument();
      expect(screen.queryByRole('option', { name: 'Other Motor Vehicles' })).not.toBeInTheDocument();
    } finally {
      picklists.PropertyDescription = kinds ?? [];
    }
  });

  it('with a value that is refused says so on the field, which takes the focus', async () => {
    mount();
    await choose('Was anything taken?', 'Yes');
    await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
    await user.click(await screen.findByRole('option', { name: 'Computer Hardware/Software' }));
    const value = screen.getByRole('textbox', { name: /^Value/ });
    await user.type(value, '12.50');
    await user.click(button('Add the item'));
    await waitFor(() => expect(value).toHaveFocus());
    expect(value).toHaveAccessibleDescription(/The value is whole dollars, with no cents\./);
    await user.type(value, '0');
    expect(value).not.toHaveAccessibleDescription(/whole dollars/);
  });
});

describe('an item’s serial number', () => {
  it('is sent as marked on an item that can be told apart, shown on the list, and never in a sentence', async () => {
    mount();
    await addLaptop('7hx-Q2T3');
    const taken = within(screen.getByRole('list', { name: 'What was taken' }));
    expect(taken.getByText('7hx-Q2T3')).toBeInTheDocument();
    await choose('Do we know who did it?', 'Nobody saw anyone');
    const narrative = screen.getByRole<HTMLTextAreaElement>('textbox', { name: /What you saw and did/ });
    expect(narrative.value).toBe('No suspect was seen.');

    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(sent[0]?.property[0]?.new?.details).toMatchObject({
      isIdentifiable: true,
      serialNumberState: 'Known',
      serialNumber: '7hx-Q2T3',
    });
  });

  it('is refused where it has no letter or digit, and the item is not added', async () => {
    mount();
    await addLaptop('--- ');
    expect(await screen.findByText(/A serial number has at least one letter or digit/)).toBeInTheDocument();
    expect(screen.queryByRole('list', { name: 'What was taken' })).not.toBeInTheDocument();
    // The focus moves once the message is drawn.
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Serial number/ })).toHaveFocus());
  });

  it('brings a question where it matches an item on file, and "Use this one" sends the record in its place', async () => {
    mount();
    await addLaptop('7HXQ2T3');
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: [],
          reports: [],
          property: [itemQuestion(body.property[0]?.ref, { matches: [onFile] })],
          vehicles: [],
        })(),
    ];
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('region', { name: 'Before this is saved: 1 question' });
    expect(within(asked).getByRole('group', { name: 'Is Dell on file already?' })).toBeInTheDocument();
    expect(within(asked).getByText('Same serial number')).toBeInTheDocument();
    // Nothing here is "a question this page cannot ask" any more.
    expect(within(asked).queryByText(/this page cannot ask/)).not.toBeInTheDocument();

    await user.click(within(asked).getByRole('button', { name: 'Save as draft with these answers' }));
    expect(within(asked).getByText('1 still to answer.')).toBeInTheDocument();
    expect(sent).toHaveLength(1);

    await user.click(within(asked).getByRole('button', { name: /^Use this one ?for Dell: No\. 88/ }));
    await user.click(within(asked).getByRole('button', { name: 'Save as draft with these answers' }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(sent).toHaveLength(2);
    // The record on file, under the same key, with the value the officer gave: nothing new, and no number sent again.
    expect(sent[1]?.property).toEqual([
      {
        ref: sent[0]?.property[0]?.ref,
        propertyItemId: 'prop-9',
        roles: [{ roleId: 'id-7', facts: { value: 900, isValueUnknown: false } }],
        differentFromRefs: [],
      },
    ]);
    expect(JSON.stringify(sent[1])).not.toContain('7HXQ2T3');
    // The offense still follows the item, and is still listed as nobody's choice.
    expect(listed(sent[1])).toContain('offense=23F FromEntries');
  });

  it('of two items that read alike asks about each by its place, and says when both are one record', async () => {
    mount();
    await addLaptop('7HXQ2T3');
    await addLaptop('8JYR3U4');
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: [],
          reports: [],
          property: body.property.map((p) => itemQuestion(p.ref, { matches: [onFile] })),
          vehicles: [],
        })(),
    ];
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('region', { name: 'Before this is saved: 2 questions' });
    const first = within(asked).getByRole('group', { name: 'Is Dell, item 1 on file already?' });
    const second = within(asked).getByRole('group', { name: 'Is Dell, item 2 on file already?' });
    await user.click(within(first).getByRole('button', { name: /^Use this one/ }));
    expect(within(asked).queryByText(/are saved as one item/)).not.toBeInTheDocument();
    await user.click(within(second).getByRole('button', { name: /^Use this one/ }));
    expect(within(second).getByText(/are saved as one item/)).toBeInTheDocument();
    expect(within(first).queryByText(/are saved as one item/)).not.toBeInTheDocument();
    await user.click(within(asked).getByRole('button', { name: 'Save as draft with these answers' }));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]?.property.map((p) => p.propertyItemId)).toEqual(['prop-9']);
  });

  it('asks about two new items that may be one, and "Not the same" is answered on the later one with the reason', async () => {
    mount();
    await addLaptop('7HXQ2T3');
    await addLaptop('7HXQ2T3', 'Lenovo');
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: [],
          reports: [],
          property: [
            itemQuestion(body.property[1]?.ref, {
              matches: [onFile],
              reasonRequired: true,
              sameAsEntries: [{ ref: body.property[0]?.ref, index: 0, action: 2, evidence: ['SameSerial'] }],
            }),
          ],
          vehicles: [],
        })(),
    ];
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('region', { name: 'Before this is saved: 1 question' });
    expect(within(asked).getByText(/both new on this page, may be one\s+item/)).toBeInTheDocument();

    await user.click(within(asked).getByRole('checkbox', { name: 'Not the same: Lenovo is another item' }));
    await user.click(within(asked).getByRole('button', { name: 'Save as draft with these answers' }));
    expect(within(asked).getByText('Your agency asks for the reason.')).toBeInTheDocument();
    expect(sent).toHaveLength(1);

    await user.type(within(asked).getByRole('textbox', { name: /How you know it is another item/ }), 'Two laptops');
    await user.click(within(asked).getByRole('button', { name: 'Save as draft with these answers' }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(sent[1]?.property[1]?.new).toMatchObject({
      reviewedMatchItemIds: ['prop-9'],
      notDuplicateReason: 'Two laptops',
    });
    expect(sent[1]?.property[1]?.differentFromRefs).toEqual([sent[0]?.property[0]?.ref]);
    // The first of the two was asked nothing.
    expect(sent[1]?.property[0]?.new).toMatchObject({ reviewedMatchItemIds: null, notDuplicateReason: null });
    expect(sent[1]?.property[0]?.differentFromRefs).toEqual([]);
  });

  it('keeps the page as it was on "Back to the page", with the number still on the item', async () => {
    mount();
    await addLaptop('7HXQ2T3');
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: [],
          reports: [],
          property: [itemQuestion(body.property[0]?.ref, { matches: [onFile] })],
          vehicles: [],
        })(),
    ];
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('region', { name: 'Before this is saved: 1 question' });
    await user.click(within(asked).getByRole('button', { name: 'Back to the page' }));
    expect(within(screen.getByRole('list', { name: 'What was taken' })).getByText('7HXQ2T3')).toBeInTheDocument();
    // Where the question was about, not at Who.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'What was taken' })).toHaveFocus());
    expect(sent).toHaveLength(1);
  });

  it('closes its question when the item is taken off while it is asked', async () => {
    mount();
    await addLaptop('7HXQ2T3');
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: [],
          reports: [],
          property: [itemQuestion(body.property[0]?.ref, { matches: [onFile] })],
          vehicles: [],
        })(),
    ];
    await user.click(button(/^Save as draft/));
    await screen.findByRole('region', { name: 'Before this is saved: 1 question' });
    await user.click(button(/^Take off\s*Dell/));
    expect(screen.queryByRole('region', { name: /^Before this is saved/ })).not.toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]?.property).toEqual([]);
  });

  it('of an agency with no role for a stolen item holds the save, which is not told as one that may have been saved', async () => {
    const roles = picklists.PropertyInvolvementRole;
    picklists.PropertyInvolvementRole = [item('5', 'Recovered')];
    try {
      mount();
      await addLaptop();
      await user.click(button(/^Save as draft/));
      const said = await screen.findByText(/has none for a stolen item/);
      await waitFor(() => expect(said).toHaveFocus());
      expect(screen.queryByText(/may have been saved/)).not.toBeInTheDocument();
      expect(sent).toHaveLength(0);
    } finally {
      picklists.PropertyInvolvementRole = roles ?? [];
    }
  });
});

describe('a victim found on file', () => {
  it('named twice on the page is one victim of the report, as the answers left them', async () => {
    mount();
    for (const last of ['Rivera', 'Riviera']) {
      await user.click(await screen.findByRole('button', { name: 'Add a person who is not on file' }));
      await user.type(screen.getByRole('textbox', { name: /^Last name/ }), last);
      await user.click(button('Add to the report'));
      await user.click(await screen.findByRole('button', { name: new RegExp(`^Victim: ${last}`) }));
    }
    const candidate = {
      nameId: 'n-9',
      recordNumber: 9,
      nameType: 'Person',
      lastOrBusinessName: 'Rivera',
      firstName: 'Ana',
      middleName: null,
      dateOfBirth: null,
      strength: 'Possible',
      evidence: [],
    };
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: body.people.map((p) => ({ ref: p.ref, matches: [{ candidate, action: 1 }] })),
          reports: [],
          property: [],
          vehicles: [],
        })(),
    ];
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('region', { name: 'Before this is saved: 2 questions' });
    for (const use of within(asked).getAllByRole('button', { name: /^Use this one/ })) await user.click(use);
    await user.click(within(asked).getByRole('button', { name: 'Save as draft with these answers' }));
    await waitFor(() => expect(sent).toHaveLength(2));
    const only = sent[0]?.people[0]?.ref;
    expect(sent[1]?.people.map((p) => p.ref)).toEqual([only]);
    expect(sent[1]?.victims.map((v) => v.personRef)).toEqual([only]);
    expect(listed(sent[1]).filter((f) => f.startsWith('25='))).toHaveLength(1);
  });
});

describe('what changed since a save whose answer was lost', () => {
  it('is named on the report the first press saved: the item, and each answer for the state report', async () => {
    mount();
    await addLaptop('7HXQ2T3');
    answers = [
      () => {
        throw new Error('away');
      },
      refuse(409, { code: 'report.already-started', incidentId: 'i1', recordNumber: 10101 }),
    ];
    await user.click(button(/^Save as draft/));
    await screen.findByText('The report may have been saved');
    await user.click(button(/^Take off\s*Dell/));
    await choose('Was anything taken?', 'No');
    await choose('Any sign the victim was chosen out of bias?', 'No');
    await user.click(button(/^Save as draft/));
    const message = (await screen.findByText('Saved earlier as ID 10101')).closest('[tabindex="-1"]') as HTMLElement;
    expect(
      within(message)
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual([
      'Dell (Computer Hardware/Software, $900): take it off',
      'NIBRS: attempted or completed',
      'NIBRS: bias',
      'NIBRS: property',
    ]);
    expect(message).not.toHaveTextContent('7HXQ2T3');
  });
});
