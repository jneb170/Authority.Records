// The assault page (roadmap 4.13, entry by type, "Assault or family violence", E15): what assault.ts and violence.ts cannot reach.
// The order of the questions, what "Save and submit" waits for, the family violence section in the one save and a refusal on its
// own field, the note beside a simple assault, and the section one press away on a theft.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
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

const type = (over: Record<string, unknown>) => ({
  hint: '',
  group: 'Crime',
  pattern: 'Assault',
  kind: null as string | null,
  openParts: [],
  putsChargeOn: false,
  sentencesStartNarrative: true,
  charges: [] as unknown[],
  ...over,
});
const assault = type({ id: 't1', name: 'Assault' });
const threat = type({ id: 't2', name: 'Terroristic threat', kind: 'Threat' });
const theft = type({ id: 't3', name: 'Theft', pattern: 'Theft' });
const information = type({ id: 't4', name: 'Other information report', group: 'NoCrime', pattern: 'Information' });

const item = (value: string, label: string) => ({ id: `id-${value}`, value, label, isActive: true });
const picklists: Record<string, unknown[]> = {
  NameInvolvementRole: [
    item('Victim', 'Victim'),
    item('ReportingParty', 'Reporting Party / Complainant'),
    item('Suspect', 'Suspect'),
  ],
};
const list = (codes: [string, string][], maxValues = 1, standAlone: string[] = []) => ({
  codes: codes.map(([code, meaning]) => ({ code, meaning })),
  maxValues,
  standAlone,
  exclusivePairs: [],
});
const codeLists = {
  attemptedCompleted: list([['C', 'Completed']]),
  locationType: list([['20', 'Residence/Home']]),
  biasMotivation: list([['88', 'None']]),
  offenderSuspectedOfUsing: list([['N', 'Not Applicable']]),
  victimType: list([['I', 'Individual']]),
  weaponForce: list(
    [
      ['40', 'Personal Weapons'],
      ['99', 'None'],
      ['50', 'Poison'],
    ],
    3,
    ['99'],
  ),
  injury: list(
    [
      ['N', 'None'],
      ['M', 'Apparent Minor Injury'],
    ],
    5,
    ['N'],
  ),
  relationship: list([
    ['SE', 'Victim Was Spouse'],
    ['GP', 'Victim Was Grandparent'],
  ]),
  circumstances: list(
    [
      ['01', 'Argument'],
      ['06', 'Domestic Violence'],
      ['20', 'Criminal Killed by Private Citizen'],
    ],
    2,
  ),
  offenses: [
    { code: '13A', name: 'Aggravated Assault', circumstances: ['01', '06'] },
    { code: '13B', name: 'Simple Assault', circumstances: [] },
    { code: '13C', name: 'Intimidation', circumstances: [] },
    { code: '23H', name: 'All Other Larceny', circumstances: [] },
  ],
  rules: { cyberspaceLocationType: '58', organizationVictimTypes: ['B'] },
};
const texas = 'Code of Criminal Procedure art. 2A.202';
const { choices, law } = emptySection();
const asks = {
  timeZoneId: 'America/Chicago',
  asksByStateLaw: true,
  asksLethality: false,
  choices,
  law,
  signRelationships: ['SE', 'BG'],
  assaultMilitaryLaw: texas as string | null,
};
interface Body {
  offenses: { offenseCode: string; details: Record<string, unknown> }[];
  victims: { personRef: string; details: Record<string, unknown>; relationships?: { code: string }[] }[];
  familyViolence?: Record<string, unknown> & { victims: Record<string, unknown>[] };
  filledAnswers: { answer: string; value: string; kind: string }[];
}
const { ApiProblem } = await import('../../../api/problems');
const sent: Body[] = [];
let refuseNext: (() => Error) | undefined;
let readAsks: () => unknown = () => asks;
const saved = { id: 'i1', recordNumber: 10101, details: { incidentNum: '26-004600', description: '' } };
const answer = (data: unknown) => Promise.resolve({ data });
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: async (path: string, init?: { params?: { path?: { type?: string } } }) => {
      if (path === '/api/v1/entry-types/for-entry') return answer({ types: [assault, threat, theft, information] });
      if (path === '/api/v1/nibrs/code-lists') return answer(codeLists);
      if (path === '/api/v1/incidents/family-violence/for-entry') return { data: readAsks() };
      if (path === '/api/v1/incidents/{id}') return answer(saved);
      if (path.startsWith('/api/v1/picklists')) return answer(picklists[init?.params?.path?.type ?? ''] ?? []);
      return answer([]);
    },
    POST: async (path: string, init: { body: Body }) => {
      if (path === '/api/v1/incidents/start') {
        sent.push(structuredClone(init.body));
        const refusal = refuseNext?.();
        refuseNext = undefined;
        if (refusal) throw refusal;
        return { data: { incident: saved, recordNumber: 10101, linked: [] } };
      }
      return answer({ items: [] });
    },
  },
}));
const { EntryScreen } = await import('./EntryScreen');

const mount = (typeId: string) => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const { container } = render(
    <QueryClientProvider client={client}>
      <EntryScreen typeId={typeId} />
    </QueryClientProvider>,
  );
  return Object.assign(client, { container });
};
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

const familyViolence = 'Is this family violence?';
const card = (name: string) => within(screen.getByRole('region', { name }));
const tick = async (question: string | RegExp, option: string | RegExp) =>
  user.click(within(await screen.findByRole('group', { name: question })).getByRole('checkbox', { name: option }));
const pick = async (question: string | RegExp, option: string | RegExp) => {
  await user.click(await screen.findByRole('button', { name: question }));
  await user.click(await screen.findByRole('option', { name: option }));
};
async function add(first: string, last: string, role: RegExp) {
  await user.click(await screen.findByRole('button', { name: 'Add a person who is not on file' }));
  await user.type(screen.getByRole('textbox', { name: /^Last name/ }), last);
  await user.type(screen.getByRole('textbox', { name: 'First name' }), first);
  await user.click(button('Add to the report'));
  await user.click(await screen.findByRole('button', { name: role }));
}
async function addBoth() {
  await add('Ana', 'Rivera', /^Victim, and reported it/);
  await add('Luis', 'Rivera', /^Suspect/);
  await choose('Do we know who did it?', 'We know who');
}

beforeEach(() => {
  sent.length = 0;
  refuseNext = undefined;
  readAsks = () => asks;
});

describe('the assault page', () => {
  it('asks family violence first, and sends the section with the answers in one save', async () => {
    const { container } = mount('t1');
    await choose(familyViolence, /^Yes/);
    await addBoth();
    await pick(/How does the victim know them/, 'Husband or wife');
    await choose('What did they do?', /^Hit, pushed or grabbed/);
    await tick(/^Was .*Rivera.* hurt\?/, /^Minor injury/);
    await tick('Was a weapon or force used?', /^Hands, fists/);
    const violence = card('Family violence');
    await user.click(
      within(violence.getByRole('radiogroup', { name: /Children present/ })).getByRole('radio', { name: 'Yes' }),
    );
    const cards = screen.getAllByRole('region').map((r) => r.querySelector('h2')?.textContent);
    expect(cards.filter(Boolean)).toEqual([
      'What happened',
      'Who',
      'What they did',
      'When and where',
      'Family violence',
      'Narrative',
      'For the state report',
    ]);
    // Only a person is the victim of an assault.
    expect(screen.queryByRole('button', { name: 'Add a business' })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    const body = await saveDraft();
    expect(body.offenses.map((o) => [o.offenseCode, o.details.weapons])).toEqual([
      ['13B', [{ code: '40', automatic: false }]],
    ]);
    expect(body.victims[0]).toMatchObject({ details: { injuries: ['M'] }, relationships: [{ code: 'SE' }] });
    expect(body.familyViolence).toMatchObject({
      answer: 'Yes',
      childrenPresent: true,
      victims: [{ personRef: body.victims[0]?.personRef, roleId: 'id-Victim' }],
    });
    const listed = body.filledAnswers.map((f) => `${f.answer} ${f.value}`);
    expect(listed).toEqual(expect.arrayContaining(['offense 13B', '7 C', '13 40', '33 M', '35 01SE']));
  });

  it('holds a submit on family violence, then what they did, then bias, and a draft on none of them', async () => {
    mount('t1');
    await screen.findByRole('radiogroup', { name: familyViolence });
    const heldOn = async (name: string) => {
      await user.click(button('Save and submit'));
      const asked = await screen.findByRole('radiogroup', { name });
      expect(asked).toHaveAccessibleDescription(/Answer this before the report is submitted/);
    };
    await heldOn(familyViolence);
    await choose(familyViolence, 'No');
    await heldOn('What did they do?');
    await choose('What did they do?', /^Threatened/);
    // A threat has neither an injury nor a weapon.
    expect(screen.queryByRole('group', { name: 'Was a weapon or force used?' })).not.toBeInTheDocument();
    await heldOn('Any sign the victim was chosen out of bias?');
    expect(sent).toHaveLength(0);
    expect((await saveDraft()).familyViolence).toMatchObject({ answer: 'No', victims: [] });
  });

  it('sends nothing of the section while nobody has answered, and does not wait for a question it could not read', async () => {
    readAsks = () => {
      throw new ApiProblem(500, { status: 500, title: 'No' });
    };
    mount('t1');
    expect(await screen.findByText(/Could not load the family violence question/)).toBeInTheDocument();
    await user.click(button('Save and submit'));
    expect(await screen.findByRole('radiogroup', { name: 'What did they do?' })).toHaveAccessibleDescription(
      /Answer this before/,
    );
    expect(await saveDraft()).not.toHaveProperty('familyViolence');
  });

  it('holds a draft on a notice with no time, and shows a refusal of the section on its own field', async () => {
    mount('t1');
    await choose(familyViolence, /^Yes/);
    await add('Ana', 'Rivera', /^Victim, and reported it/);
    await choose(/^Written notice given to the victim/, 'No');
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText('Choose why the notice was not given.')).toBeInTheDocument();
    expect(sent).toHaveLength(0);
    await pick(/Why the notice was not given/, 'The victim is a child');
    expect(screen.queryByText('Choose why the notice was not given.')).not.toBeInTheDocument();
    const refusal: Record<string, unknown> = {
      code: 'validation',
      part: 'familyViolence',
      errors: { 'FamilyViolence.Victims[0].NoticeNotGiven': ['That reason is not offered.'] },
    };
    refuseNext = () => new ApiProblem(400, { status: 400, ...refusal });
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText('That reason is not offered.')).toBeInTheDocument();
    expect(sent).toHaveLength(1);
    expect(screen.queryByText('Not saved')).not.toBeInTheDocument();
  });

  it('says beside a simple assault that breathing was impeded, and changes nothing', async () => {
    mount('t1');
    await choose(familyViolence, /^Possible|^It may be/);
    await add('Ana', 'Rivera', /^Victim, and reported it/);
    await choose('What did they do?', /^Hit, pushed or grabbed/);
    const note = /you answered that breathing or circulation was impeded/;
    expect(screen.queryByText(note)).not.toBeInTheDocument();
    await choose(/^Breathing or circulation impeded/, 'Yes');
    expect(screen.getByText(note)).toBeInTheDocument();
    expect(block().getByText('Simple Assault (13B)')).toBeInTheDocument();
    await choose('What did they do?', /^Choked/);
    expect(screen.queryByText(note)).not.toBeInTheDocument();
  });

  it('asks what led to an aggravated assault, and never fills it in', async () => {
    mount('t1');
    await add('Ana', 'Rivera', /^Victim, and reported it/);
    await choose('What did they do?', /^Used or showed a weapon/);
    const led = await screen.findByRole('group', { name: 'What led to it?' });
    expect(within(led).queryByRole('checkbox', { name: /Private Citizen/ })).not.toBeInTheDocument();
    await tick('What led to it?', 'Argument (01)');
    const body = await saveDraft();
    expect(body.victims[0]?.details.circumstances).toEqual(['01']);
    expect(body.filledAnswers.map((f) => f.answer)).not.toContain('31');
  });

  it('says that how somebody was hurt is not saved while nobody has said what was done', async () => {
    mount('t1');
    await addBoth();
    const unsaved = () => block().queryByText(/how the victim knows the suspect.*is not saved while it is so/);
    expect(unsaved()).not.toBeInTheDocument();
    await pick(/How does the victim know them/, 'Husband or wife');
    expect(unsaved()).toBeInTheDocument();
    await choose('What did they do?', /^Hit, pushed or grabbed/);
    expect(unsaved()).not.toBeInTheDocument();
  });

  it('says which answers a threat does not take, and has them back when the answer is corrected again', async () => {
    mount('t1');
    await addBoth();
    await choose('What did they do?', /^Used or showed a weapon/);
    await tick(/^Was .*Rivera.* hurt\?/, /^Minor injury/);
    await tick('Was a weapon or force used?', /^Hands, fists/);
    await tick('What led to it?', 'Argument (01)');
    const unsaved = () => block().queryByText(/^Your answers about /);
    expect(unsaved()).not.toBeInTheDocument();
    await choose('What did they do?', /^Hit, pushed or grabbed/);
    expect(unsaved()).toHaveTextContent('Your answers about what led to it: the state report does not ask them');
    // The same of a type that is a threat by itself, whose page has no part for what they did.
    await changeTo('Terroristic threat');
    expect(unsaved()).toHaveTextContent(
      'Your answers about whether somebody was hurt, the weapon or force and what led to it:',
    );
    await changeTo('Assault');
    await choose('What did they do?', /^Used or showed a weapon/);
    expect(unsaved()).not.toBeInTheDocument();
    expect((await saveDraft()).victims[0]?.details).toMatchObject({ injuries: ['M'], circumstances: ['01'] });
  });

  it('still waits for family violence after a second read of the question failed', async () => {
    const client = mount('t1');
    await screen.findByRole('radiogroup', { name: familyViolence });
    readAsks = () => {
      throw new ApiProblem(503, { status: 503, title: 'No' });
    };
    await act(() => client.refetchQueries({ queryKey: ['family-violence', 'for-entry'] }));
    expect(client.getQueryState(['family-violence', 'for-entry'])?.status).toBe('error');
    await user.click(button('Save and submit'));
    expect(await screen.findByRole('radiogroup', { name: familyViolence })).toHaveAccessibleDescription(
      /Answer this before the report is submitted/,
    );
    expect(sent).toHaveLength(0);
  });

  it('warns under a “no” about a victim’s answers, also where no notice lists them any more', async () => {
    mount('t1');
    await choose(familyViolence, /^Yes/);
    await add('Ana', 'Rivera', /^Victim, and reported it/);
    await choose(/^Breathing or circulation impeded/, 'Yes');
    await choose(familyViolence, 'No');
    expect(screen.getByText(/Only the written notice is saved/)).toBeInTheDocument();
  });

  it('takes an answer from the state’s full list as the officer’s own', async () => {
    mount('t1');
    await addBoth();
    await choose('What did they do?', /^Hit, pushed or grabbed/);
    await pick(/How does the victim know them/, /full list/);
    await pick(/Which answer/, /Grandparent/);
    await pick(/Something else/, /Poison/);
    const body = await saveDraft();
    expect(body.victims[0]?.relationships).toMatchObject([{ code: 'GP' }]);
    expect(body.offenses[0]?.details.weapons).toMatchObject([{ code: '50' }]);
    expect(body.filledAnswers.map((f) => f.answer)).not.toEqual(expect.arrayContaining(['35']));
    expect(body.filledAnswers.map((f) => f.answer)).not.toEqual(expect.arrayContaining(['13']));
  });

  it('has a Texas report say whether the suspect is in the military where the section does not ask', async () => {
    mount('t1');
    const box = () => screen.getByRole('textbox', { name: 'What you saw and did' });
    await choose(familyViolence, /^Yes/);
    expect(box()).not.toHaveAccessibleDescription(/military/);
    await choose(familyViolence, 'No');
    expect(box()).toHaveAccessibleDescription(new RegExp(`in the military \\(${texas}\\)`));
  });

  it('names no Texas article at an agency of another state', async () => {
    readAsks = () => ({ ...asks, asksByStateLaw: false, law: null, assaultMilitaryLaw: null });
    mount('t1');
    await choose(familyViolence, 'No');
    expect(screen.getByRole('textbox', { name: 'What you saw and did' })).not.toHaveAccessibleDescription(/military/);
    expect(document.body.textContent).not.toMatch(/art\. \d|Penal Code|PC 22/);
  });
});

describe('a theft changed to an assault', () => {
  const kept = /What you answered about a theft, and what was taken, is kept on this page/;
  const toAssault = async () => {
    await changeTo('Assault');
    await screen.findByRole('radiogroup', { name: 'What did they do?' });
  };

  it('says that an item half typed in is not saved', async () => {
    mount('t3');
    await choose('Did they get away with anything?', 'Yes');
    await user.type(await screen.findByRole('textbox', { name: 'Make' }), 'Trek');
    await toAssault();
    expect(screen.getByText(kept)).toBeInTheDocument();
  });

  it('says so of the answer about force, and says nothing where nothing of a theft was answered', async () => {
    mount('t3');
    await screen.findByRole('radiogroup', { name: 'What kind of theft?' });
    await toAssault();
    expect(screen.queryByText(kept)).not.toBeInTheDocument();
    await changeTo('Theft');
    await choose('What kind of theft?', 'From a pocket');
    await choose(/^Was any force or threat used/, 'Yes');
    await toAssault();
    expect(screen.getByText(kept)).toBeInTheDocument();
  });

  it('leaves no way to call an assault attempted, also where that list stood open', async () => {
    mount('t3');
    await choose('What kind of theft?', 'From a pocket');
    await choose('Did they get away with anything?', 'Yes');
    await user.click(block().getByRole('button', { name: /^Change\s*attempted or completed/ }));
    const select = () => block().queryByRole('button', { name: /Attempted or completed$/ });
    expect(select()).toBeInTheDocument();
    await toAssault();
    await choose('What did they do?', /^Hit, pushed or grabbed/);
    expect(block().getByText(/Every assault is completed/)).toBeInTheDocument();
    expect(select()).not.toBeInTheDocument();
  });
});

describe('family violence on the other pages', () => {
  it('is one press away on a theft, waits for nothing there, and goes with the save', async () => {
    mount('t3');
    await screen.findByRole('radiogroup', { name: 'What kind of theft?' });
    expect(screen.queryByRole('radiogroup', { name: familyViolence })).not.toBeInTheDocument();
    await user.click(button('Family violence'));
    await choose(familyViolence, /^Yes/);
    expect((await saveDraft()).familyViolence).toMatchObject({ answer: 'Yes' });
  });

  it('opens by itself after a change of type once a relationship is a sign, and answers nothing', async () => {
    mount('t1');
    await screen.findByRole('radiogroup', { name: familyViolence });
    await addBoth();
    await pick(/How does the victim know them/, 'Husband or wife');
    await changeTo('Theft');
    const asked = await card('Family violence').findByRole('radiogroup', { name: familyViolence });
    expect(within(asked).queryByRole('radio', { checked: true })).not.toBeInTheDocument();
    expect(screen.getByText(/What you answered about an assault is kept on this page/)).toBeInTheDocument();
    expect(await saveDraft()).not.toHaveProperty('familyViolence');
  });

  it('keeps an answer on a type that asks nothing of the kind, and somebody half typed in under Who', async () => {
    mount('t1');
    await choose(familyViolence, /^Yes/);
    await user.click(await screen.findByRole('button', { name: 'Add a person who is not on file' }));
    await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Rivera');
    await changeTo('Other information report');
    expect(screen.getByRole('textbox', { name: /^Last name/ })).toHaveValue('Rivera');
    expect(card('Family violence').getByRole('radio', { name: /^Yes, this is/ })).toBeChecked();
  });
});
