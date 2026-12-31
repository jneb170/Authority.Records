// The fraud page (roadmap 4.13, entry by type, "Fraud or identity theft"), and what a burglary says once force was answered on a theft
// (ruled 31 December 2026): what fills.ts cannot reach. The kind, online or not, what is asked of money, a card and an identity, and
// what a change of type keeps and does not save.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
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

/** The article the server names for the agency's state, or null. */
let identityLaw: string | null = null;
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
const theft = type({ id: 't1', name: 'Theft' });
const burglary = type({
  id: 't2',
  name: 'Burglary',
  pattern: 'Burglary',
  charges: [charge('c-home', 'Burglary of a habitation', '220'), charge('c-shop', 'Burglary of a building', '220')],
});
const vandalism = type({ id: 't3', name: 'Vandalism', pattern: 'Vandalism' });
const fraud = type({ id: 't4', name: 'Fraud or identity theft', pattern: 'Fraud' });
const scam = type({ id: 't5', name: 'Phone scam', pattern: 'Fraud', kind: 'WireOrPhone' });

const item = (value: string, label: string) => ({ id: `id-${value}`, value, label, isActive: true });
const picklists: Record<string, unknown[]> = {
  NameInvolvementRole: [
    item('Victim', 'Victim'),
    item('ReportingParty', 'Reporting Party / Complainant'),
    item('Suspect', 'Suspect'),
  ],
  PropertyDescription: [
    item('06', 'Clothes/Furs'),
    item('09', 'Credit/Debit Cards'),
    item('20', 'Money'),
    item('37', 'Trucks'),
    item('66', 'Identity-Intangible'),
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
    { code: '26A', name: 'False Pretenses/Swindle/Confidence Game' },
    { code: '26B', name: 'Credit Card/Automated Teller Machine Fraud' },
    { code: '26E', name: 'Wire Fraud' },
    { code: '26F', name: 'Identity Theft' },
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
        return answer({ types: [theft, burglary, vandalism, fraud, scam], identityTheftReportLaw: identityLaw });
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
const addItem = async (kind: string, value = '') => {
  await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
  await user.click(await screen.findByRole('option', { name: kind }));
  if (value) await user.type(screen.getByRole('textbox', { name: /in dollars/ }), value);
  await user.click(button('Add the item'));
};

beforeEach(() => {
  sent.length = 0;
  lacking = [];
  identityLaw = null;
});

describe('the fraud page', () => {
  it('asks what kind it was and what was lost, and files one fraud with the money and the card', async () => {
    const { container } = mount('t4');
    expect(await screen.findByRole('group', { name: /When it happened, or began/ })).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Found out' })).toBeInTheDocument();
    await choose('What kind of fraud?', /card/);
    expect(await block().findByText('Credit Card/Automated Teller Machine Fraud (26B)')).toBeInTheDocument();
    await choose('Did they get the money or the goods?', 'Yes');
    await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
    // The commonest first: money, a card, an identity.
    expect(screen.getAllByRole('option').map((o) => o.textContent)).toEqual([
      'Money',
      'Credit/Debit Cards',
      'Identity-Intangible',
      'Clothes/Furs',
      'Trucks',
    ]);
    await user.click(screen.getByRole('option', { name: 'Credit/Debit Cards' }));
    // No field a card's number could go in, and no value the state would not count.
    for (const name of [/Serial number/, 'Make', 'Model', 'Color', /in dollars/])
      expect(screen.queryByRole('textbox', { name })).not.toBeInTheDocument();
    await user.click(button('Add the item'));
    await user.click(button('Another item'));
    await addItem('Money', '500');
    await choose('Do we know who did it?', 'Nobody saw anyone');
    expect(block().getByText(/^Not suspected of using any/)).toBeInTheDocument();
    await choose('Kind of place', 'Online');
    expect(block().getByText(/\(58\)/)).toBeInTheDocument();
    // The internet was the means, so it is asked what was used, and nothing is answered for the officer.
    expect(block().queryByText(/^Not suspected of using any/)).not.toBeInTheDocument();
    expect(block().getByRole('group', { name: /Was a phone or computer used to do it\?/ })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    const body = await saveDraft();
    expect(body.offenses).toEqual([
      expect.objectContaining({
        offenseCode: '26B',
        propertyLoss: null,
        details: expect.objectContaining({ attemptedCompleted: 'C', locationType: '58' }) as unknown,
      }),
    ]);
    expect(
      body.property.map((p) => [p.new.details.propertyDescriptionCode, p.roles[0]?.roleId, p.roles[0]?.facts.value]),
    ).toEqual([
      ['09', 'id-7', null],
      ['20', 'id-7', 500],
    ]);
    expect(body.filledAnswers).toContainEqual(expect.objectContaining({ answer: '9', value: '58' }));
  });

  it('waits for the kind before it is submitted, asks none the type has chosen, and files an attempt', async () => {
    mount('t4');
    await screen.findByRole('radiogroup', { name: 'What kind of fraud?' });
    await user.click(button('Save and submit'));
    const kind = screen.getByRole('radiogroup', { name: 'What kind of fraud?' });
    await waitFor(() => expect(kind).toHaveAccessibleDescription(/Answer this before the report is submitted\./));
    expect(sent).toHaveLength(0);
    await changeTo('Phone scam');
    expect(screen.queryByRole('radiogroup', { name: 'What kind of fraud?' })).not.toBeInTheDocument();
    await choose('Did they get the money or the goods?', 'No');
    expect((await saveDraft()).offenses).toEqual([
      expect.objectContaining({
        offenseCode: '26E',
        propertyLoss: '1',
        details: expect.objectContaining({ attemptedCompleted: 'A' }) as unknown,
      }),
    ]);
  });

  it('asks whether it was online at a place on file, whose own kind stands otherwise', async () => {
    mount('t5');
    await user.type(await screen.findByRole('combobox', { name: 'Location' }), '1400');
    await user.click(await screen.findByRole('option', { name: /1400 Kestrel/ }));
    const online = await screen.findByRole('checkbox', { name: 'It happened online' });
    expect(block().getByText(/\(20\)/)).toBeInTheDocument();
    await user.click(online);
    expect(block().getByText(/\(58\)/)).toBeInTheDocument();
    expect((await saveDraft()).offenses[0]?.details.locationType).toBe('58');
  });

  it('says what the state asks of a report of identity theft only where the server names the law', async () => {
    identityLaw = 'Code of Criminal Procedure art. 2A.201';
    const first = mount('t4');
    await choose('What kind of fraud?', /story/);
    expect(screen.queryByText(/2A\.201/)).not.toBeInTheDocument();
    await choose('What kind of fraud?', /identity/);
    expect(screen.getByText(/what the investigation found \(Code of Criminal Procedure art\. 2A\.201\)/)).toBeVisible();
    first.unmount();
    identityLaw = null;
    mount('t4');
    await choose('What kind of fraud?', /identity/);
    expect(screen.queryByText(/what the investigation found/)).not.toBeInTheDocument();
  });

  it('keeps its answers on another type, and says that they are not saved', async () => {
    mount('t4');
    await choose('What kind of fraud?', /story/);
    await choose('Kind of place', 'Online');
    await choose('Did they get the money or the goods?', 'Yes');
    await addItem('Trucks', '900');
    await changeTo('Theft');
    await choose('What kind of theft?', /^Anything else/);
    expect(screen.getByText(/^What kind of fraud it was is kept on this page/)).toBeInTheDocument();
    expect(screen.getByText(/^“Online” is kept on this page, and is not saved/)).toBeInTheDocument();
    expect(screen.getByText(/takes no item of this kind in this kind of theft/)).toBeInTheDocument();
    const body = await saveDraft();
    expect(body.offenses.map((o) => [o.offenseCode, o.details.locationType])).toEqual([['23H', null]]);
  });
});

describe('a burglary that was a theft with force', () => {
  it('files the burglary and asks for the robbery beside it, which it never fills in', async () => {
    mount('t1');
    await choose('What kind of theft?', /purse/i);
    await choose(/Was any force or threat used/, 'Yes');
    expect(block().queryByText(/\(23H\)/)).not.toBeInTheDocument();
    await changeTo('Burglary');
    expect(await block().findByText('Burglary/Breaking & Entering (220)')).toBeInTheDocument();
    expect(block().getByText('Robbery (120)')).toBeInTheDocument();
    const owed =
      /Add the robbery \(120\).* its victim is a person, with any injury, the weapon or force, and how they know/;
    expect(block().getByText(owed)).toBeInTheDocument();
    expect(screen.getByRole('radiogroup', { name: /Was any force/ })).toHaveAccessibleDescription(owed);
    const body = await saveDraft();
    expect(body.offenses.map((o) => o.offenseCode)).toEqual(['220']);
  });

  it('says nothing of a robbery once the answer is No', async () => {
    mount('t1');
    await choose('What kind of theft?', /purse/i);
    await choose(/Was any force or threat used/, 'Yes');
    await changeTo('Burglary');
    await choose(/Was any force or threat used/, 'No');
    expect(screen.queryByText('Robbery (120)')).not.toBeInTheDocument();
    expect(block().getByText('Burglary/Breaking & Entering (220)')).toBeInTheDocument();
  });
});
