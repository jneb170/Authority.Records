// The theft page and "Change type" on the entry page (roadmap 4.13, entry by type, "Theft", E3, E10): what fills.ts cannot
// reach. The kind of theft and the line to robbery, a business as the victim, what "Save and submit" waits for, the charges a
// type names, and that a change of type keeps what the officer entered and works out the rest anew.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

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
  hasPermission: () => true,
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
const theft = type({
  id: 't1',
  name: 'Theft',
  charges: [charge('c-small', 'Theft under $750', '23H'), charge('c-big', 'Theft over $750', '23H')],
});
const shoplifting = type({ id: 't2', name: 'Shoplifting', kind: 'Shoplifting' });
const burglary = type({
  id: 't3',
  name: 'Vehicle burglary',
  pattern: 'VehicleBurglary',
  putsChargeOn: true,
  charges: [charge('c-car', 'Burglary of vehicle', '23F')],
});
const information = type({ id: 't4', name: 'Other information report', group: 'NoCrime', pattern: 'Information' });
const foundProperty = type({ id: 't5', name: 'Found property', pattern: 'FoundProperty' });

const item = (value: string, label: string) => ({ id: `id-${value}`, value, label, isActive: true });
const picklists: Record<string, unknown[]> = {
  NameInvolvementRole: [
    item('Victim', 'Victim'),
    item('ReportingParty', 'Reporting Party / Complainant'),
    item('Suspect', 'Suspect'),
  ],
  PropertyDescription: [
    item('04', 'Bicycles'),
    item('06', 'Clothes/Furs'),
    item('38', 'Vehicle Parts/Accessories'),
    item('01', 'Aircraft'),
  ],
  PropertyInvolvementRole: [item('7', 'Stolen'), item('5', 'Recovered')],
};
const list = (codes: [string, string][]) => ({ codes: codes.map(([code, meaning]) => ({ code, meaning })) });
const codeLists = {
  attemptedCompleted: list([
    ['A', 'Attempted'],
    ['C', 'Completed'],
  ]),
  locationType: list([
    ['08', 'Department/Discount Store'],
    ['20', 'Residence/Home'],
    ['58', 'Cyberspace'],
  ]),
  biasMotivation: list([['88', 'None']]),
  offenderSuspectedOfUsing: list([['N', 'Not Applicable']]),
  victimType: list([
    ['B', 'Business'],
    ['G', 'Government'],
    ['I', 'Individual'],
  ]),
  offenses: [
    { code: '23C', name: 'Shoplifting' },
    { code: '23F', name: 'Theft From Motor Vehicle' },
    { code: '23H', name: 'All Other Larceny' },
  ],
  rules: { cyberspaceLocationType: '58', organizationVictimTypes: ['B', 'G'] },
};
interface Body {
  entryTypeId: string;
  chargeIds: string[];
  people: { ref: string; new?: Record<string, unknown> | null }[];
  offenses: { offenseCode: string; details: Record<string, unknown> }[];
  property: { roles: { roleId: string; involvedOn?: string }[] }[];
  victims: { personRef: string; details: { victimType: string; offenseCodes: string[] } }[];
  filledAnswers: { answer: string; value: string; kind: string }[];
}
const { ApiProblem } = await import('../../../api/problems');
const sent: Body[] = [];
let refuseNext: ((body: Body) => Error) | undefined;
const saved = { id: 'i1', recordNumber: 10101, details: { incidentNum: '26-004600', description: '' } };
const answer = (data: unknown) => Promise.resolve({ data });
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init?: { params?: { path?: { type?: string } } }) => {
      if (path === '/api/v1/entry-types/for-entry')
        return answer({ types: [theft, shoplifting, burglary, foundProperty, information] });
      if (path === '/api/v1/nibrs/code-lists') return answer(codeLists);
      if (path === '/api/v1/incidents/{id}') return answer(saved);
      if (path.startsWith('/api/v1/picklists')) return answer(picklists[init?.params?.path?.type ?? ''] ?? []);
      return answer([]);
    },
    POST: async (path: string, init: { body: Body }) => {
      if (path === '/api/v1/incidents/start') {
        sent.push(structuredClone(init.body));
        const refusal = refuseNext?.(init.body);
        refuseNext = undefined;
        if (refusal) throw refusal;
        return { data: { incident: saved, recordNumber: 10101, linked: [] } };
      }
      return answer({ items: [] });
    },
  },
}));
const { EntryScreen } = await import('./EntryScreen');

const mount = (typeId: string) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <EntryScreen typeId={typeId} />
    </QueryClientProvider>,
  );
const user = userEvent.setup();
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const group = (name: string | RegExp) => within(screen.getByRole('radiogroup', { name }));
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
const forceQuestion = 'Was any force or threat used, or did the victim resist?';

async function addShop(role: RegExp = /^Victim/) {
  await user.click(await screen.findByRole('button', { name: 'Add a business' }));
  await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Harlan Outfitters');
  await user.click(button('Add to the report'));
  if (role.source === '^Victim') return user.click(await screen.findByRole('button', { name: role }));
  await user.click(await screen.findByRole('button', { name: /Role of Harlan Outfitters/ }));
  await user.click(await screen.findByRole('option', { name: role }));
}
async function addCoat() {
  await choose('Did they get away with anything?', 'Yes');
  await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
  await user.click(await screen.findByRole('option', { name: 'Clothes/Furs' }));
  await user.click(button('Add the item'));
}

beforeEach(() => {
  sent.length = 0;
  refuseNext = undefined;
});

describe('the theft page', () => {
  it('asks what kind it was, fills in the offense from the answer, and has no accessibility finding', async () => {
    const { container } = mount('t1');
    expect(await screen.findByRole('group', { name: /Found missing/ })).toBeInTheDocument();
    expect(block().getByText('Answer “What kind of theft?” above.')).toBeInTheDocument();
    await choose('What kind of theft?', /yard or a porch/);
    expect(block().getByText('All Other Larceny (23H)')).toBeInTheDocument();
    expect(screen.queryByRole('radiogroup', { name: forceQuestion })).not.toBeInTheDocument();
    await addCoat();
    expect(screen.queryByText(/attached to the car/)).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    const body = await saveDraft();
    expect(body.offenses.map((o) => [o.offenseCode, o.details.attemptedCompleted])).toEqual([['23H', 'C']]);
    expect(body.filledAnswers).toContainEqual(
      expect.objectContaining({ answer: 'offense', value: '23H', kind: 'FromEntries' }),
    );
  });

  it('files a shop as the victim once the officer says what kind it is, at a kind of store', async () => {
    mount('t2');
    // The type says what kind of theft it is: it is not asked.
    expect(await screen.findByRole('radiogroup', { name: forceQuestion })).toBeInTheDocument();
    expect(screen.queryByRole('radiogroup', { name: 'What kind of theft?' })).not.toBeInTheDocument();
    expect(group('Kind of place').queryByRole('radio', { name: 'Home or driveway' })).not.toBeInTheDocument();
    await choose('Kind of place', 'Department or discount store');
    await choose(forceQuestion, 'No');
    await addShop();
    await user.click(await screen.findByRole('radiogroup', { name: 'What kind of victim is Harlan Outfitters?' }));
    expect(
      group('What kind of victim is Harlan Outfitters?').queryByRole('radio', { name: /Individual/ }),
    ).not.toBeInTheDocument();
    await choose('What kind of victim is Harlan Outfitters?', /Business/);
    const body = await saveDraft();
    const [shop] = body.people;
    expect(shop?.new).toMatchObject({ nameType: 'Business', lastOrBusinessName: 'Harlan Outfitters' });
    expect(body.victims).toEqual([
      expect.objectContaining({ personRef: shop?.ref, details: { victimType: 'B', offenseCodes: ['23C'] } }),
    ]);
    expect(body.filledAnswers.map((f) => `${f.answer}=${f.value}`)).toEqual(
      expect.arrayContaining(['offense=23C', '9=08', '24=23C']),
    );
    expect(body.filledAnswers.some((f) => f.answer === '25')).toBe(false);
  });

  it('files the shop as the victim also where it was entered twice and is one record on file', async () => {
    mount('t2');
    await choose(forceQuestion, 'No');
    await addShop(/^Reporting Party/);
    await addShop();
    await choose('What kind of victim is Harlan Outfitters?', /Business/);
    const candidate = { nameId: 'n1', recordNumber: 41, lastOrBusinessName: 'Harlan Outfitters', nameType: 'Business' };
    const matches = [{ action: 2, candidate: { ...candidate, firstName: null, middleName: null, evidence: [] } }];
    refuseNext = (body) =>
      new ApiProblem(409, {
        status: 409,
        code: 'report.possible-duplicates',
        people: body.people.map(({ ref }) => ({ ref, matches })),
        reports: [],
      } as never);
    await saveDraft();
    const asked = within(await screen.findByRole('region', { name: /^Before this is saved/ }));
    for (const use of asked.getAllByRole('button', { name: /^Use this one/ })) await user.click(use);
    await user.click(asked.getByRole('button', { name: 'Save as draft with these answers' }));
    await waitFor(() => expect(sent).toHaveLength(2));
    const [shop, ...others] = sent[1]?.people ?? [];
    expect([shop, others]).toEqual([expect.objectContaining({ nameId: 'n1' }), []]);
    expect(sent[1]?.victims).toEqual([
      expect.objectContaining({ personRef: shop?.ref, details: { victimType: 'B', offenseCodes: ['23C'] } }),
    ]);
  });

  it('says why a business with the role Suspect is no offender for the state report', async () => {
    mount('t2');
    await choose(forceQuestion, 'No');
    await choose('Do we know who did it?', /We know who/);
    expect(block().getByText('Nobody yet: give them the role Suspect under Who.')).toBeInTheDocument();
    await addShop(/^Suspect/);
    expect(block().getByText(/^Nobody yet: only a person is an offender for the state report/)).toBeInTheDocument();
  });

  it('fills in no offense with force or a threat, says so, and keeps what was entered', async () => {
    mount('t2');
    await choose(forceQuestion, 'No');
    await addCoat();
    await choose(forceQuestion, 'Yes');
    expect(
      block().getByText(/With force or a threat this is a robbery for the state report. Choose the offense/),
    ).toBeInTheDocument();
    expect(
      within(screen.getByRole('list', { name: 'What was taken' })).getAllByText('Clothes/Furs')[0],
    ).toBeInTheDocument();
    const body = await saveDraft();
    expect(body.offenses).toEqual([]);
    expect(body.filledAnswers.some((f) => f.answer === 'offense')).toBe(false);
  });

  it('keeps a Yes to force where the kind or the type is corrected afterwards, in view and counted', async () => {
    mount('t1');
    await choose('What kind of theft?', /pocket/);
    await choose(forceQuestion, 'Yes');
    await choose('What kind of theft?', /yard or a porch/);
    expect(group(forceQuestion).getByRole('radio', { name: 'Yes' })).toBeChecked();
    expect(block().getByText(/this is a robbery for the state report/)).toBeInTheDocument();
    await changeTo('Vehicle burglary');
    expect(group(forceQuestion).getByRole('radio', { name: 'Yes' })).toBeChecked();
    expect(block().getByText(/this is a robbery for the state report/)).toBeInTheDocument();
    // Taken back there, the offense comes, and the question the focus is on does not go.
    await choose(forceQuestion, 'No');
    expect(block().getByText('Theft From Motor Vehicle (23F)')).toBeInTheDocument();
    expect(group(forceQuestion).getByRole('radio', { name: 'No' })).toHaveFocus();
  });

  it('holds "Save and submit" for the kind, then for force and bias, and never a draft', async () => {
    mount('t1');
    await screen.findByRole('radiogroup', { name: 'What kind of theft?' });
    await user.click(button('Save and submit'));
    const kind = await screen.findByRole('radiogroup', { name: 'What kind of theft?' });
    await waitFor(() => expect(kind).toHaveAccessibleDescription(/Answer this before the report is submitted/));
    await choose('What kind of theft?', /pocket/);
    await user.click(button('Save and submit'));
    await waitFor(() =>
      expect(screen.getByRole('radiogroup', { name: forceQuestion })).toHaveAccessibleDescription(/Answer this before/),
    );
    expect(sent).toHaveLength(0);
    await saveDraft();
  });

  it('offers the charges the type names, puts none on by itself, and sends the one chosen as the officer’s', async () => {
    mount('t1');
    await user.click(await screen.findByRole('button', { name: /Usual charges for Theft/ }));
    await user.click(await screen.findByRole('option', { name: /Theft under \$750/ }));
    expect(within(screen.getByRole('list', { name: 'Offenses' })).getAllByText(/Theft under \$750/)).not.toHaveLength(
      0,
    );
    const body = await saveDraft();
    expect(body.chargeIds).toEqual(['c-small']);
    expect(body.filledAnswers.some((f) => f.answer === 'charge')).toBe(false);
  });

  it('puts the focus on the charges once the last one the type names is chosen, and its list goes', async () => {
    mount('t1');
    for (const name of [/Theft under \$750/, /Theft over \$750/]) {
      await user.click(await screen.findByRole('button', { name: /Usual charges for Theft/ }));
      await user.click(await screen.findByRole('option', { name }));
    }
    expect(screen.queryByRole('button', { name: /Usual charges for Theft/ })).not.toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Charges' })).toHaveFocus());
  });
});

describe('an item on the theft page', () => {
  const recovered = () => screen.getByRole('checkbox', { name: 'It has been recovered' });
  const startCoat = async () => {
    await choose('Did they get away with anything?', 'Yes');
    await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
    await user.click(await screen.findByRole('option', { name: 'Clothes/Furs' }));
  };

  it('got back already asks its date, and goes on the report as stolen and as recovered', async () => {
    mount('t2');
    await startCoat();
    expect(screen.queryByLabelText(/^Date recovered/)).not.toBeInTheDocument();
    await user.click(recovered());
    // Without the date the state report cannot take it, so the item waits for it.
    await user.click(button('Add the item'));
    const date = screen.getByLabelText(/^Date recovered/);
    expect(await screen.findByText('Enter the date the item was recovered.')).toBeInTheDocument();
    await waitFor(() => expect(date).toHaveFocus());
    fireEvent.change(date, { target: { value: '2999-01-01' } });
    await user.click(button('Add the item'));
    expect(await screen.findByText('The date cannot be after today.')).toBeInTheDocument();
    fireEvent.change(date, { target: { value: '2026-03-02' } });
    await user.click(button('Add the item'));
    expect(
      within(screen.getByRole('list', { name: 'What was taken' })).getByText(/recovered Mar 2, 2026/),
    ).toBeVisible();
    const body = await saveDraft();
    expect(body.property.map((p) => p.roles)).toEqual([
      [
        { roleId: 'id-7', facts: { value: null, isValueUnknown: true } },
        { roleId: 'id-5', involvedOn: '2026-03-02', facts: { value: null, isValueUnknown: true } },
      ],
    ]);
    expect(body.offenses[0]?.details.attemptedCompleted).toBe('C');
  });

  it('says so where the kind of theft chosen since takes no item of its kind', async () => {
    mount('t1');
    await choose('Did they get away with anything?', 'Yes');
    await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
    await user.click(await screen.findByRole('option', { name: 'Bicycles' }));
    await user.click(button('Add the item'));
    expect(screen.queryByText(/takes no item of this kind/)).not.toBeInTheDocument();
    await choose('What kind of theft?', /pocket/);
    expect(screen.getByText(/The state report takes no item of this kind/)).toBeVisible();
    await choose('What kind of theft?', /yard or a porch/);
    expect(screen.queryByText(/takes no item of this kind/)).not.toBeInTheDocument();
  });

  it('says that None is not filled in where the officer said the theft was completed', async () => {
    mount('t2');
    await choose('Did they get away with anything?', 'No');
    expect(await block().findByText('Nothing taken: None (1)')).toBeVisible();
    await user.click(block().getByRole('button', { name: /^Change\s*attempted or completed/ }));
    await user.click(block().getByRole('button', { name: /Attempted or completed/ }));
    await user.click(await screen.findByRole('option', { name: 'Completed (C)' }));
    expect(await block().findByText(/Not filled in: “None” goes with an attempted theft only/)).toBeVisible();
    expect(block().queryByText('Nothing taken: None (1)')).not.toBeInTheDocument();
  });
});

describe('"Change type" on the entry page', () => {
  it('lists the types that have a page, keeps what was entered, and fills the rest in from the new one', async () => {
    mount('t3');
    await choose('Was anything taken?', 'No');
    await choose('Kind of place', 'Home or driveway');
    await user.type(screen.getByRole('textbox', { name: 'Description' }), 'Taken in the night');
    expect(await screen.findByRole('button', { name: /^Take off.*Burglary of vehicle/ })).toBeInTheDocument();

    await user.click(button('Change type'));
    const dialog = within(await screen.findByRole('dialog', { name: 'Change type' }));
    expect(dialog.queryByRole('button', { name: /Found property/ })).not.toBeInTheDocument();
    await user.click(dialog.getByRole('button', { name: /^Theft/ }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('Taken in the night');
    expect(group('Did they get away with anything?').getByRole('radio', { name: 'No' })).toBeChecked();
    expect(screen.queryByRole('button', { name: /^Take off.*Burglary of vehicle/ })).not.toBeInTheDocument();
    await choose('What kind of theft?', /yard or a porch/);
    const body = await saveDraft();
    expect([body.entryTypeId, body.chargeIds]).toEqual(['t1', []]);
    expect(body.offenses).toEqual([
      expect.objectContaining({
        offenseCode: '23H',
        details: expect.objectContaining({ attemptedCompleted: 'A', locationType: '20' }) as unknown,
      }),
    ]);
  });

  it('keeps an answer the officer chose as theirs, on the offense of the new type', async () => {
    mount('t3');
    await choose(/^Any sign the victim/, 'No');
    await changeTo('Theft');
    await choose('What kind of theft?', /yard or a porch/);
    const body = await saveDraft();
    expect(body.offenses[0]?.details.biasMotivations).toEqual(['88']);
  });

  it('leaves the type’s charge off once the officer took it off, also after a change there and back', async () => {
    mount('t3');
    await user.click(await screen.findByRole('button', { name: /^Take off/ }));
    await changeTo('Theft');
    await changeTo('Vehicle burglary');
    expect(screen.queryByRole('button', { name: /^Take off.*Burglary of vehicle/ })).not.toBeInTheDocument();
    expect((await saveDraft()).chargeIds).toEqual([]);
  });

  it('offers the vehicle burglary page for something taken from a car', async () => {
    mount('t1');
    await choose('What kind of theft?', 'From a car');
    await user.click(button('Change to Vehicle burglary'));
    expect(await screen.findByRole('radiogroup', { name: 'Was anything taken?' })).toBeInTheDocument();
    // The button went with its question, so the part it stood in has the focus, and the change is read out.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'What happened' })).toHaveFocus());
    expect(screen.getByText('This report is now: Vehicle burglary. What you entered is kept.')).toHaveAttribute(
      'role',
      'status',
    );
    expect(screen.queryByRole('radiogroup', { name: 'What kind of theft?' })).not.toBeInTheDocument();
  });

  it('says nothing more of the sentences of the type before', async () => {
    mount('t3');
    await choose('Do we know who did it?', 'Nobody saw anyone');
    await choose('Any sign the victim was chosen out of bias?', 'No');
    await user.click(button('Save and submit'));
    expect(await screen.findByText(/^Add what you saw and did\./)).toBeInTheDocument();
    await changeTo('Other information report');
    expect(screen.queryByText(/^Add what you saw and did/)).not.toBeInTheDocument();
  });

  it('saves nothing of a crime on a report of none, and says that it is kept', async () => {
    mount('t2');
    await choose(forceQuestion, 'No');
    await changeTo('Other information report');
    expect(await screen.findByText(/are not saved with this type of report/)).toBeInTheDocument();
    const body = await saveDraft();
    expect([body.entryTypeId, body.offenses ?? []]).toEqual(['t4', []]);
  });
});
