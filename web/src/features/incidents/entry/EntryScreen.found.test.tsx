// The page of drugs or a weapon found (roadmap 4.13, entry by type, "Drugs or weapon found"): what is listed, what is asked of it, what
// holds a save, what is sent, and what comes after it. The rules alone are tested in found.test.ts.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { emptySection } from '../familyViolenceFixtures';

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to, search, hash }: { children: ReactNode; to: string; search?: object; hash?: string }) => (
    <a href={`/app${to}?${new URLSearchParams(search as Record<string, string>).toString()}${hash ? `#${hash}` : ''}`}>
      {children}
    </a>
  ),
  Navigate: ({ to }: { to: string }) => <p>Sent to {to}</p>,
  useNavigate: () => (to: object) => {
    wentTo.push(to);
    return Promise.resolve();
  },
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

/** The agency's property roles: a test takes one away. */
const allRoles = () => [item('6', 'Seized'), item('EVIDENCE', 'Evidence'), item('7', 'Stolen'), item('5', 'Recovered')];
/** Where the page sent the officer by itself. */
const wentTo: object[] = [];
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
const found = type({
  id: 't1',
  name: 'Drugs or weapon found',
  pattern: 'DrugsOrWeapon',
  charges: [charge('c-poss', 'Possession of marijuana', '35A')],
});
const possession = type({ ...found, id: 't4', name: 'Marijuana found', putsChargeOn: true });
const theft = type({ id: 't2', name: 'Theft' });
const information = type({ id: 't3', name: 'Information', pattern: 'Information', group: 'NoCrime' });

const item = (value: string, label: string) => ({ id: `id-${value}`, value, label, isActive: true });
const picklists: Record<string, unknown[]> = {
  NameInvolvementRole: [
    item('Victim', 'Victim'),
    item('ReportingParty', 'Reporting Party / Complainant'),
    item('Suspect', 'Suspect'),
  ],
  PropertyDescription: [item('07', 'Computer Hardware/Software')],
  PropertyInvolvementRole: [],
  DrugType: [
    item('B', 'Cocaine'),
    item('E', 'Marijuana'),
    item('U', 'Unknown Type Drug'),
    item('X', 'Over 3 Drug Types'),
  ],
  DrugMeasurement: [item('GM', 'Gram'), item('NP', 'Number of Plants'), item('XX', 'Not Reported')],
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
  criminalActivity: list([
    ['P', 'Possessing/Concealing'],
    ['D', 'Distributing/Selling'],
  ]),
  weaponForce: list([['12', 'Handgun']]),
  victimType: list([
    ['B', 'Business'],
    ['G', 'Government'],
    ['I', 'Individual'],
    ['S', 'Society/Public'],
  ]),
  offenses: [
    { code: '35A', name: 'Drug/Narcotic Violations' },
    { code: '35B', name: 'Drug Equipment Violations' },
    { code: '520', name: 'Weapon Law Violations' },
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
  victims: { personRef?: string | null; details: { victimType: string; offenseCodes: string[] } }[];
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
        return answer({ types: [found, theft, information, possession], identityTheftReportLaw: null });
      if (path === '/api/v1/nibrs/code-lists') return answer(codeLists);
      if (path === '/api/v1/incidents/family-violence/for-entry') return answer(familyViolence);
      if (path === '/api/v1/incidents/{id}') return answer(saved);
      if (path === '/api/v1/locations/{id}') return answer(home);
      if (path.startsWith('/api/v1/picklists')) return answer(picklists[init?.params?.path?.type ?? ''] ?? []);
      return answer([]);
    },
    POST: async (path: string, init: { body: Body }) => {
      if (path === '/api/v1/incidents/start') {
        sent.push(structuredClone(init.body));
        return { data: { incident: saved, recordNumber: 10101, linked: [] } };
      }
      if (path === '/api/v1/locations/search') return answer({ items: [home] });
      return answer({ items: [] });
    },
  },
}));
const home = {
  id: 'loc-1',
  recordNumber: 4,
  kind: 'Address',
  streetLine: '1400 Kestrel Ave',
  streets: '1400 Kestrel Ave',
  premiseTypeCode: '20',
};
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
const pick = async (label: RegExp, option: string | RegExp) => {
  await user.click(await screen.findByRole('button', { name: label }));
  await user.click(await screen.findByRole('option', { name: option }));
};
const addDrug = async (name = 'Marijuana', amount = '2.5') => {
  await user.click(await screen.findByRole('button', { name: /^(Add a|Another) drug$/ }));
  await pick(/Which drug\?/, name);
  if (amount) {
    await user.type(screen.getByRole('textbox', { name: 'Amount' }), amount);
    await pick(/Measured in/, 'Gram');
  } else await user.click(screen.getByRole('checkbox', { name: 'Amount not known yet' }));
  await user.click(button('Add this drug'));
};
const addHandgun = async () => {
  await user.click(await screen.findByRole('button', { name: /^(Add a|Another) weapon$/ }));
  await pick(/What kind of weapon\?/, 'Handgun');
  await user.type(screen.getByRole('textbox', { name: 'Make' }), 'Glock');
  await user.type(screen.getByRole('textbox', { name: 'Serial number' }), 'ABC123');
  await user.click(button('Add this weapon'));
};
const doing = (thing: string) => screen.getByRole('group', { name: `What were they doing with the ${thing}?` });

beforeEach(() => {
  sent.length = 0;
  wentTo.length = 0;
  lacking = [];
  picklists.PropertyInvolvementRole = allRoles();
});

describe('the page of drugs or a weapon found', () => {
  it('files each kind that is listed, once, against society, in one save', async () => {
    const { container } = mount('t1');
    expect(await screen.findByRole('group', { name: /When it was found/ })).toBeInTheDocument();
    expect(block().getByText(/List what was found, above/)).toBeInTheDocument();
    await addDrug();
    await user.click(button('Add drug equipment'));
    await user.click(button('Add this equipment'));
    await addHandgun();
    const listed = within(screen.getByRole('list', { name: 'What was found' })).getAllByRole('listitem');
    expect(listed).toHaveLength(3);
    expect(listed[0]).toHaveTextContent('2.5 grams of marijuana');
    expect(listed[2]).toHaveTextContent(/Glock.*Handgun.*ABC123/);
    await user.click(within(doing('drugs')).getByRole('checkbox', { name: 'Had it, or hid it' }));
    await user.click(within(doing('drugs')).getByRole('checkbox', { name: 'Sold it or gave it out' }));
    await user.click(within(doing('weapon')).getByRole('checkbox', { name: 'Had it, or hid it' }));
    expect(block().getByText(/Drug\/Narcotic Violations \(35A\)/)).toBeInTheDocument();
    expect(block().getByText(/Society\/Public/)).toBeInTheDocument();
    // One bias question for the three of them, and nobody can be put on as the victim.
    expect(screen.getAllByText(/Any sign that this was done out of bias\?/)).toHaveLength(1);
    expect((await axe(container)).violations).toEqual([]);

    const body = await saveDraft();
    expect(body.offenses.map((o) => [o.offenseCode, o.details.criminalActivities, o.details.weapons])).toEqual([
      ['35A', ['P', 'D'], undefined],
      ['35B', [], undefined],
      ['520', ['P'], [{ code: '12', automatic: false }]],
    ]);
    expect(body.victims).toHaveLength(1);
    expect(body.victims[0]?.personRef ?? null).toBeNull();
    expect(body.victims[0]?.details).toMatchObject({ victimType: 'S', offenseCodes: ['35A', '35B', '520'] });
    expect(body.property.map((p) => [p.new.details.propertyDescriptionCode, p.roles[0]?.roleId])).toEqual([
      ['10', 'id-6'],
      ['11', 'id-6'],
      ['13', 'id-EVIDENCE'],
    ]);
    expect(body.property[0]?.roles[0]?.facts).toMatchObject({
      value: null,
      isValueUnknown: false,
      drugLines: [{ drugTypeId: 'id-E', quantity: 2.5, measurementId: 'id-GM' }],
    });
    // What they were doing is the officer's own answer: never listed as filled in, so the state report takes it as theirs.
    expect(body.filledAnswers.map((f) => f.answer)).not.toContain('12');
    expect(body.filledAnswers).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ answer: '13', value: '12' }),
        expect.objectContaining({ answer: '25', value: 'S' }),
      ]),
    );
  });

  it('leaves the type’s own charge off while nothing listed is of its offense, and says so', async () => {
    mount('t4');
    await addHandgun();
    expect(screen.getByText(/is not a charge for what was found, so it is not put on/)).toBeInTheDocument();
    await addDrug();
    expect(screen.queryByText(/is not a charge for what was found/)).not.toBeInTheDocument();
    await user.click(button(/^Take off ?2\.5 grams of marijuana/));
    const body = await saveDraft();
    expect(body.offenses.map((o) => o.offenseCode)).toEqual(['520']);
    expect(body.chargeIds).toEqual([]);
  });

  it('takes an offense off with the last thing of its kind', async () => {
    mount('t1');
    await addDrug('Cocaine', '');
    await addHandgun();
    expect(block().getByText(/\(520\)/)).toBeInTheDocument();
    await user.click(button(/^Take off ?Glock/));
    expect(block().queryByText(/\(520\)/)).not.toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'What were they doing with the weapon?' })).not.toBeInTheDocument();
    const body = await saveDraft();
    expect(body.offenses.map((o) => o.offenseCode)).toEqual(['35A']);
    expect(body.property[0]?.roles[0]?.facts.drugLines).toEqual([
      { drugTypeId: 'id-B', quantity: null, measurementId: 'id-XX' },
    ]);
  });

  it('refuses a drug with no amount, and offers no "over 3 drug types"', async () => {
    mount('t1');
    await user.click(await screen.findByRole('button', { name: 'Add a drug' }));
    await user.click(button(/Which drug\?/));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Marijuana',
      'Cocaine',
      'Unknown Type Drug',
    ]);
    await user.click(screen.getByRole('option', { name: 'Marijuana' }));
    await user.click(button('Add this drug'));
    const amount = screen.getByRole('textbox', { name: 'Amount' });
    expect(amount).toHaveAccessibleDescription(/Enter how much there was/);
    await waitFor(() => expect(amount).toHaveFocus());
    // Typed in and not on the list, it holds a draft too.
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText(/Nothing is saved yet: this is not on the report/)).toHaveFocus();
    expect(sent).toHaveLength(0);
  });

  it('counts in plants only what the save takes that way, and drops it where the drug is changed', async () => {
    mount('t1');
    const measures = async () => {
      await user.click(button(/Measured in/));
      const offered = (await screen.findAllByRole('option')).map((o) => o.textContent);
      await user.keyboard('{Escape}');
      return offered;
    };
    await user.click(await screen.findByRole('button', { name: 'Add a drug' }));
    await pick(/Which drug\?/, 'Marijuana');
    await user.type(screen.getByRole('textbox', { name: 'Amount' }), '4');
    await pick(/Measured in/, 'Number of Plants');
    await pick(/Which drug\?/, 'Cocaine');
    expect(await measures()).toEqual(['Gram']);
    await user.click(button('Add this drug'));
    expect(button(/Measured in/)).toHaveAccessibleDescription(/Choose what the amount is measured in/);
  });

  it('holds the submit, and no draft, for what was found and for what they were doing with it', async () => {
    mount('t1');
    await user.type(await screen.findByRole('textbox', { name: /What happened|Description/ }), 'Stopped a car');
    await user.click(button('Save and submit'));
    expect(await screen.findByText('List what was found before the report is submitted.')).toBeInTheDocument();
    await addDrug();
    await user.click(button('Save and submit'));
    await waitFor(() => expect(doing('drugs')).toHaveFocus());
    expect(doing('drugs')).toHaveAccessibleDescription('Answer this before the report is submitted.');
    expect(sent).toHaveLength(0);
    await saveDraft();
  });

  it('says which role the agency has none of, and saves nothing', async () => {
    picklists.PropertyInvolvementRole = allRoles().filter((r) => r.value !== 'EVIDENCE');
    mount('t1');
    await addHandgun();
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText(/list of property roles has none for evidence/)).toHaveFocus();
    expect(sent).toHaveLength(0);
  });

  it('asks nothing of what was found of somebody who may not put property on a report, and does not hold their submit for it', async () => {
    lacking = ['property.write'];
    mount('t1');
    expect(await screen.findByText(/Your roles don’t let you put property on a report/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a drug' })).not.toBeInTheDocument();
    await user.click(button('Save and submit'));
    expect(screen.queryByText('List what was found before the report is submitted.')).not.toBeInTheDocument();
  });

  it('offers nobody as a victim, and says that somebody had it', async () => {
    mount('t1');
    expect(await screen.findByRole('radiogroup', { name: 'Do we know who had it?' })).toBeInTheDocument();
    expect(screen.queryByText('Do we know who did it?')).not.toBeInTheDocument();
    await choose('Do we know who had it?', 'Nobody was there, and nobody was seen');
    await addDrug();
    const body = await saveDraft();
    expect((body as unknown as { unknownOffender: boolean }).unknownOffender).toBe(true);
  });
});

describe('after the save', () => {
  it('leads on to the arrest and the evidence, each where it is this officer’s to do', async () => {
    mount('t1');
    await addDrug();
    await choose('Do we know who had it?', 'We know who');
    await saveDraft();
    expect(await screen.findByRole('link', { name: 'Open the report' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Add the arrest' })).toHaveAttribute(
      'href',
      '/app/arrests/new?incident=i1',
    );
    expect(screen.getByRole('link', { name: 'Take the evidence in' })).toHaveAttribute(
      'href',
      expect.stringMatching(/#sec-property$/),
    );
  });
  it('offers no arrest on a report sent for review, which takes none until it is decided', async () => {
    mount('t1');
    await addDrug();
    await user.click(within(doing('drugs')).getByRole('checkbox', { name: 'Had it, or hid it' }));
    await choose('Do we know who had it?', 'We know who');
    await choose(/done out of bias/, 'No');
    await user.click(button('Save and submit'));
    expect(await screen.findByRole('link', { name: 'Take the evidence in' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Add the arrest' })).not.toBeInTheDocument();
  });
  it('goes straight to the report where there is neither', async () => {
    lacking = ['arrest.write', 'evidence.intake'];
    mount('t1');
    await addDrug();
    await choose('Do we know who had it?', 'We know who');
    await saveDraft();
    await waitFor(() => expect(wentTo).toEqual([expect.objectContaining({ params: { incidentId: 'i1' } })]));
  });
});

describe('a change of type', () => {
  it('keeps what was found on the page, says that it is not saved, and saves none of it', async () => {
    mount('t1');
    await addDrug();
    await changeTo('Theft');
    expect(screen.getByText(/The drugs or weapon found, .* are not saved with/)).toBeInTheDocument();
    const body = await saveDraft();
    expect([body.property, body.offenses.map((o) => o.offenseCode)]).toEqual([[], []]);
  });
  it('has it back with the type', async () => {
    mount('t1');
    await addDrug();
    await changeTo('Information');
    expect(screen.getByText(/The drugs or weapon found, .* are not saved with/)).toBeInTheDocument();
    await changeTo('Drugs or weapon found');
    expect(screen.getByRole('list', { name: 'What was found' })).toHaveTextContent('2.5 grams of marijuana');
  });
});
