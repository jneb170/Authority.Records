// The pages of a missing person, found property and a welfare check (roadmap 4.13, entry by type, "The four that are no crime"): what is
// asked first, what holds a submit, what is sent, and that nothing of a crime or of an entry in the state files is ever said. The rules
// alone are tested in noCrime.test.ts, sentences.test.ts and startRequest.test.ts.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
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

/** Where the page sent the officer by itself. */
const wentTo: object[] = [];
/** The permissions a test takes from the officer. */
let lacking: string[] = [];
const item = (value: string, label: string) => ({ id: `id-${value}`, value, label, isActive: true });
const type = (id: string, name: string, pattern: string, group = 'NoCrime') => ({
  id,
  name,
  pattern,
  group,
  hint: '',
  kind: null,
  openParts: [],
  putsChargeOn: false,
  sentencesStartNarrative: true,
  charges: [],
});
const types = [
  type('missing', 'Missing person', 'MissingPerson'),
  type('found', 'Found property', 'FoundProperty'),
  type('welfare', 'Welfare check', 'WelfareCheck'),
  type('theft', 'Theft', 'Theft', 'Crime'),
  type('info', 'Information', 'Information'),
];
const allRoles = () => [
  item('MissingPerson', 'Missing Person'),
  item('Runaway', 'Runaway'),
  item('ParentGuardian', 'Parent/Guardian'),
  item('ReportingParty', 'Reporting Party / Complainant'),
  item('Owner', 'Owner'),
  item('Involved', 'Involved'),
  item('Victim', 'Victim'),
  item('Suspect', 'Suspect'),
];
const picklists: Record<string, unknown[]> = {
  PropertyDescription: [
    item('03', 'Automobiles'),
    item('07', 'Computer Hardware/Software'),
    item('25', 'Purses/Handbags/Wallets'),
    item('29', 'Structures-Single Occupancy Dwellings'),
    item('66', 'Identity-Intangible'),
    item('75', 'Portable Electronic Communications'),
  ],
  PropertyInvolvementRole: [item('FOUND', 'Found'), item('7', 'Stolen')],
};
const texas = {
  childArticle: 'Code of Criminal Procedure art. 63.00905(a)',
  adultArticle: 'Code of Criminal Procedure art. 63.009(a)',
  adultAge: 18,
  withinHours: 2,
  childAlso: ['Into the state system and the national center (art. 63.00905(a)(3)).'],
  adultAlso: ['Report the name to the return center, if applicable (art. 63.009(a)(3)).'],
};
let law: typeof texas | null = texas;
interface Body {
  reportedOn: string | null;
  occurredOn?: string | null;
  people: {
    ref: string;
    new?: Record<string, unknown> | null;
    roles: { roleId: string; descriptionAtTime?: string }[];
  }[];
  offenses?: unknown[] | null;
  victims?: unknown[] | null;
  property?: { new: { details: Record<string, unknown> }; roles: { roleId: string; facts: object }[] }[] | null;
  narrative: { content: string } | null;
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
        return answer({ types, identityTheftReportLaw: null, missingPersonEntryLaw: law });
      if (path === '/api/v1/incidents/family-violence/for-entry') return answer(familyViolence);
      if (path === '/api/v1/incidents/{id}') return answer(saved);
      if (path.startsWith('/api/v1/picklists')) return answer(picklists[init?.params?.path?.type ?? ''] ?? []);
      return answer([]);
    },
    POST: async (path: string, init: { body: Body }) => {
      if (path === '/api/v1/incidents/start') {
        sent.push(structuredClone(init.body));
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
/** A person who is not on file, given one of the page's quick roles. */
async function add(last: string, first: string, quick: string, born = '') {
  await user.click(await screen.findByRole('button', { name: 'Add a person who is not on file' }));
  await user.type(screen.getByRole('textbox', { name: /^Last name/ }), last);
  await user.type(screen.getByRole('textbox', { name: 'First name' }), first);
  if (born) fireEvent.change(screen.getByLabelText('Date of birth'), { target: { value: born } });
  await user.click(button('Add to the report'));
  await user.click(await screen.findByRole('button', { name: `${quick}: ${last}, ${first}` }));
}
const reminder = () => screen.getByRole('region', { name: '2 hours from the report' });
const headings = () => screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent);

beforeEach(() => {
  sent.length = 0;
  wentTo.length = 0;
  lacking = [];
  law = texas;
  picklists.NameInvolvementRole = allRoles();
  picklists.PropertyInvolvementRole = [item('FOUND', 'Found'), item('7', 'Stolen')];
});

describe('the page of a missing person', () => {
  it('begins with the reminder, then who, when and where, with nothing of a crime and no accessibility finding', async () => {
    const { container } = mount('missing');
    expect(await screen.findByRole('group', { name: /Last seen/ })).toBeInTheDocument();
    expect(headings().slice(0, 4)).toEqual([
      '2 hours from the report',
      'What happened',
      'Who is missing, and who reported it',
      'When and where they were last seen',
    ]);
    expect(
      screen.queryByText(/For the state report|out of bias|family violence|What was taken|burglary|NIBRS/i),
    ).not.toBeInTheDocument();
    await add('Okafor', 'Ada', 'Missing', '2012-03-04');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('counts two hours from "Reported on", in the agency’s time, and follows it', async () => {
    mount('missing');
    fireEvent.change(await screen.findByLabelText('Reported on, date'), { target: { value: '2026-12-30' } });
    const time = screen.getByRole('textbox', { name: 'Reported on, time' });
    fireEvent.change(time, { target: { value: '2315' } });
    fireEvent.blur(time);
    await waitFor(() => expect(reminder()).toHaveTextContent(/2 hours later\s*Dec 31, 2026, 01:15 CST/));
    expect(reminder()).toHaveTextContent(/Report received\s*Dec 30, 2026, 23:15 CST/);
  });

  it('names the article by the age, both until it is known, and never reads as if the entry was made', async () => {
    mount('missing');
    await waitFor(() => expect(reminder()).toHaveTextContent('63.00905(a)'));
    expect(reminder()).toHaveTextContent('63.009(a)');
    await add('Okafor', 'Ada', 'Runaway', '2012-03-04');
    expect(reminder()).toHaveTextContent('63.00905(a)');
    expect(reminder()).not.toHaveTextContent('63.009(a)');
    expect(reminder()).toHaveTextContent('A reminder only. The entry is made in the state system, not on this page');
    // Every word of the page, its narrative among them.
    const words = document.body.textContent;
    expect(words).not.toMatch(
      /\b(was|were|been|has|have) entered (in|into)\b|entered in (NCIC|TCIC)|entry (complete|confirmed|made on)/i,
    );
    expect(document.querySelector('[role="alert"]')).toBeNull();
  });

  it('lists what else is due in the same hours, for the age it is, and for both while the age is not known', async () => {
    mount('missing');
    await waitFor(() => expect(reminder()).toHaveTextContent(/Also within 2 hours/));
    const also = () =>
      within(reminder())
        .getAllByRole('listitem')
        .map((li) => li.textContent);
    expect(also()).toEqual([`Under 18: ${texas.childAlso[0]}`, `18 or older: ${texas.adultAlso[0]}`]);
    await add('Okafor', 'Ada', 'Missing', '2012-03-04');
    // One age: the line above says whose it is, and each line does not say it again.
    expect(also()).toEqual([texas.childAlso[0]]);
  });

  it('has no reminder in a state with no such article, and leaves "Reported on" to the server there', async () => {
    law = null;
    mount('missing');
    await add('Okafor', 'Ada', 'Missing');
    expect(screen.queryByText(/hours from the report|63\.00/)).not.toBeInTheDocument();
    expect((await saveDraft()).reportedOn).toBeNull();
  });

  it('asks what they wore of whoever is missing alone, saves it with the time the reminder counts from, and starts the narrative', async () => {
    mount('missing');
    await add('Okafor', 'Ada', 'Missing', '2012-03-04');
    await add('Okafor', 'Ruth', 'Parent or guardian, and reported it');
    const wore = screen.getAllByRole('textbox', { name: /Description and clothing at the time/ });
    expect(wore).toHaveLength(1);
    await user.type(wore[0] as HTMLElement, 'Red hoodie');
    expect(screen.getByRole('textbox', { name: 'What you saw and did' })).toHaveValue(
      'Ruth Okafor reported Ada Okafor missing.',
    );
    const body = await saveDraft();
    expect(body.people.map((p) => p.roles)).toEqual([
      [{ roleId: 'id-MissingPerson', descriptionAtTime: 'Red hoodie' }],
      [{ roleId: 'id-ParentGuardian' }, { roleId: 'id-ReportingParty' }],
    ]);
    expect(body.reportedOn).not.toBeNull();
    expect([body.offenses ?? [], body.victims ?? [], body.property ?? []]).toEqual([[], [], []]);
  });

  it('waits to be submitted, and no draft does, until it says who is missing', async () => {
    mount('missing');
    await user.type(await screen.findByRole('textbox', { name: 'Description' }), 'Did not come home');
    await add('Okafor', 'Ruth', 'Reported it');
    await user.click(button('Save and submit'));
    const held = await screen.findByText(/Not submitted yet: say who is missing/);
    await waitFor(() => expect(held).toHaveFocus());
    expect(sent).toHaveLength(0);
    await add('Okafor', 'Ada', 'Runaway');
    expect(screen.queryByText(/Not submitted yet/)).not.toBeInTheDocument();
    await user.type(screen.getByRole('textbox', { name: 'What you saw and did' }), ' I checked the school.');
    await user.click(button('Save and submit'));
    await waitFor(() => expect(sent).toHaveLength(1));
  });

  it('says what to do where the agency’s list has no role for somebody missing', async () => {
    picklists.NameInvolvementRole = allRoles().filter((r) => !['MissingPerson', 'Runaway'].includes(r.value));
    mount('missing');
    await user.type(await screen.findByRole('textbox', { name: 'Description' }), 'Did not come home');
    await user.click(button('Save and submit'));
    expect(await screen.findByText(/list of roles has none for a missing person.*Save as draft/)).toBeInTheDocument();
    await saveDraft();
  });

  it('does not hold somebody who may not read the names, and so can put nobody on the page', async () => {
    lacking = ['name.read'];
    mount('missing');
    await user.type(await screen.findByRole('textbox', { name: 'Description' }), 'Did not come home');
    expect(screen.queryByRole('button', { name: 'Add a person who is not on file' })).not.toBeInTheDocument();
    await user.click(button('Save and submit'));
    await waitFor(() => expect(sent).toHaveLength(1));
  });
});

describe('the page of found property', () => {
  const pick = async (label: RegExp, option: string | RegExp) => {
    await user.click(await screen.findByRole('button', { name: label }));
    await user.click(await screen.findByRole('option', { name: option }));
  };
  const addWallet = async () => {
    await pick(/Kind of item/, 'Purses/Handbags/Wallets');
    await user.type(screen.getByRole('textbox', { name: 'Color' }), 'brown');
    await user.click(button('Add the item'));
  };

  it('stands open at what was found, the commonest first, with no car, building or bare identity', async () => {
    const { container } = mount('found');
    await user.click(await screen.findByRole('button', { name: /Kind of item/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Purses/Handbags/Wallets',
      'Portable Electronic Communications',
      'Computer Hardware/Software',
    ]);
    await user.keyboard('{Escape}');
    expect(headings().slice(0, 4)).toEqual([
      'What happened',
      'What was found',
      'When and where it was found',
      'Who found it, if they gave a name',
    ]);
    expect(
      screen.queryByText(/For the state report|out of bias|family violence|stolen|Suspect|burglary|NIBRS/i),
    ).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('saves the item in the role Found with no value said to be unknown, and leads on to taking it in', async () => {
    mount('found');
    await addWallet();
    expect(screen.queryByText(/not known/)).not.toBeInTheDocument();
    const body = await saveDraft();
    expect(body.property).toHaveLength(1);
    expect(body.property?.[0]?.new.details).toMatchObject({ propertyDescriptionCode: '25', color: 'brown' });
    expect(body.property?.[0]?.roles).toEqual([
      expect.objectContaining({ roleId: 'id-FOUND', facts: expect.objectContaining({ isValueUnknown: false }) }),
    ]);
    expect([body.offenses ?? [], body.victims ?? []]).toEqual([[], []]);
    expect(await screen.findByRole('link', { name: 'Take it in' })).toHaveAttribute(
      'href',
      expect.stringMatching(/#sec-property$/),
    );
  });

  it('says beforehand that somebody else takes it in, where this officer may not, and offers it to nobody else', async () => {
    lacking = ['evidence.intake'];
    mount('found');
    expect(await screen.findByText(/Your roles don’t let you take property in/)).toBeInTheDocument();
    await addWallet();
    await saveDraft();
    await waitFor(() => expect(wentTo).toEqual([expect.objectContaining({ params: { incidentId: 'i1' } })]));
  });

  it('waits to be submitted, and no draft does, until something is listed', async () => {
    mount('found');
    await user.type(await screen.findByRole('textbox', { name: 'Description' }), 'Wallet on a bench');
    await user.click(button('Save and submit'));
    const held = await screen.findByText('Not submitted yet: add what was found.');
    await waitFor(() => expect(held).toHaveFocus());
    expect(sent).toHaveLength(0);
    await saveDraft();
  });

  it('says to save a draft where the agency has no role for a found item, which no list of items can get past', async () => {
    picklists.PropertyInvolvementRole = [item('7', 'Stolen')];
    mount('found');
    await user.type(await screen.findByRole('textbox', { name: 'Description' }), 'Wallet on a bench');
    await user.click(button('Save and submit'));
    expect(await screen.findByText(/^Not submitted yet: nothing can be listed as found here/)).toHaveTextContent(
      'Save as draft, and add what was found on the report.',
    );
    expect(sent).toHaveLength(0);
    await saveDraft();
  });

  it('does not hold somebody who may not put property on a report', async () => {
    lacking = ['property.write'];
    mount('found');
    await user.type(await screen.findByRole('textbox', { name: 'Description' }), 'Wallet on a bench');
    await user.click(button('Save and submit'));
    await waitFor(() => expect(sent).toHaveLength(1));
  });

  it('keeps the item through a change of type, never as something stolen, and has it back', async () => {
    mount('found');
    await addWallet();
    await changeTo('Theft');
    expect(screen.getByText(/The found property is kept on this page, and is not saved/)).toBeInTheDocument();
    expect(screen.queryByText(/Purses\/Handbags\/Wallets/)).not.toBeInTheDocument();
    await changeTo('Information');
    expect(screen.getByText(/The found property is kept on this page, and is not saved/)).toBeInTheDocument();
    await changeTo('Found property');
    expect(screen.getByText(/Purses\/Handbags\/Wallets/)).toBeInTheDocument();
    await changeTo('Information');
    expect((await saveDraft()).property ?? []).toEqual([]);
  });
});

describe('the page of a welfare check', () => {
  it('asks who was checked on and who asked, waits for nothing, and starts the narrative from them', async () => {
    const { container } = mount('welfare');
    await add('Marsh', 'Joe', 'Checked on');
    await add('Rivera', 'Ana', 'Asked for the check');
    expect(headings().slice(0, 3)).toEqual(['What happened', 'Who was checked on, and who asked', 'When and where']);
    expect(
      screen.queryByText(/For the state report|out of bias|hours from the report|burglary|NIBRS/i),
    ).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    const body = await saveDraft();
    expect(body.people.map((p) => p.roles)).toEqual([[{ roleId: 'id-Involved' }], [{ roleId: 'id-ReportingParty' }]]);
    expect([body.offenses ?? [], body.victims ?? [], body.property ?? []]).toEqual([[], [], []]);
  });

  it('asks for no time that comes after the check was asked for, so a report of one can be saved', async () => {
    mount('welfare');
    const day = await screen.findByLabelText('Last heard from, date');
    expect(screen.getByRole('group', { name: /Became worried/ })).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: /you checked/i })).not.toBeInTheDocument();
    fireEvent.change(day, { target: { value: '2026-12-20' } });
    const time = screen.getByRole('textbox', { name: 'Last heard from, time' });
    fireEvent.change(time, { target: { value: '0900' } });
    fireEvent.blur(time);
    fireEvent.change(screen.getByLabelText('Reported on, date'), { target: { value: '2026-12-21' } });
    const reported = screen.getByRole('textbox', { name: 'Reported on, time' });
    fireEvent.change(reported, { target: { value: '1000' } });
    fireEvent.blur(reported);
    const body = await saveDraft();
    expect([body.occurredOn, body.reportedOn]).toEqual(['2026-12-20T09:00:00-06:00', '2026-12-21T10:00:00-06:00']);
  });

  it('has family violence one press away, as the pages of a missing person and found property do not', async () => {
    const { unmount } = mount('welfare');
    await user.click(await screen.findByRole('button', { name: /family violence/i }));
    expect(await screen.findByRole('heading', { name: /family violence/i })).toBeInTheDocument();
    unmount();
    mount('missing');
    await screen.findByRole('group', { name: /Last seen/ });
    expect(screen.queryByRole('button', { name: /family violence/i })).not.toBeInTheDocument();
  });
});
