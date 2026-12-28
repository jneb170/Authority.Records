// The entry page of a type (roadmap 4.13, entry by type, E9, E11 and E19 to E23): what startRequest.ts cannot reach. The
// questions of a refused save on one screen and the same report sent again with the answers, a refusal at the part it
// names, a second request that is refused after the report was saved, and a person typed in who holds the save.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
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
let incidentReviewOn = true;
vi.mock('../../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      ambiguousLocalTime: 'Ask',
      nonexistentLocalTime: 'Reject',
      state: 'TX',
      hotkeys: { save: 'Alt+S' },
      incidentReviewOn,
    },
  }),
}));

const { ApiProblem } = await import('../../../api/problems');
const information = {
  id: 't1',
  name: 'Other information report',
  hint: '',
  group: 'NoCrime',
  pattern: 'Information',
  putsChargeOn: false,
  charges: [] as unknown[],
};
const roles = [
  { id: 'r-witness', value: 'Witness', label: 'Witness', isActive: true },
  { id: 'r-owner', value: 'Owner', label: 'Owner', isActive: true },
];
const templates = [
  { id: 'n1', name: 'Statement taken', from: 'Agency', text: 'Who:\nWhat they said:', kind: 'Statement' },
];
const saved = { id: 'i1', recordNumber: 10101, details: { incidentNum: '26-004600', description: 'A wallet' } };
interface Body {
  startKey: string;
  people: { ref: string; nameId?: string; new?: Record<string, unknown>; differentFromRefs: string[] }[];
  notTheSameReportAs: string[];
  narrative: { content: string; kindId: string | null } | null;
}
let types = [information];
/** What the save answers, one after the other; each is given the body it was sent. */
let answers: ((body: Body) => unknown)[] = [];
let second: () => unknown = () => ({});
const sent: Body[] = [];
const secondSent = vi.fn();
const answer = (data: unknown) => Promise.resolve({ data });
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init?: { params?: { path?: { type?: string } } }) => {
      if (path === '/api/v1/entry-types/for-entry') return answer({ types });
      if (path === '/api/v1/incidents/{id}') return answer(saved);
      if (path.startsWith('/api/v1/narrative-templates')) return answer(templates);
      if (path.startsWith('/api/v1/picklists')) {
        const type = init?.params?.path?.type;
        if (type === 'NameInvolvementRole') return answer(roles);
        if (type === 'NarrativeKind') return answer([{ id: 'k-statement', value: 'Statement', label: 'Statement' }]);
      }
      return answer([]);
    },
    POST: async (path: string, init: { body: Body }) => {
      if (path === '/api/v1/incidents/start') {
        sent.push(structuredClone(init.body));
        const next = answers.shift() ?? (() => ({ incident: saved, recordNumber: 10101, linked: [] }));
        return { data: await Promise.resolve(next(init.body)) };
      }
      if (path === '/api/v1/names/search') return { data: { items: [] } };
      secondSent(path, init.body);
      return { data: await Promise.resolve(second()) };
    },
  },
}));
const { EntryScreen, offerDraftAfterMs } = await import('./EntryScreen');

const refuse = (status: number, problem: Record<string, unknown>) => () => {
  throw new ApiProblem(status, { status, ...problem });
};
const mount = (typeId = 't1') =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <EntryScreen typeId={typeId} />
    </QueryClientProvider>,
  );
const user = userEvent.setup();
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const description = async () => user.type(await screen.findByRole('textbox', { name: 'Description' }), 'A wallet');
/** A person who is not on file, put on the page in a role. */
async function addPerson(last: string, first: string, role = 'Witness') {
  await user.click(button('Add a person who is not on file'));
  await user.type(screen.getByRole('textbox', { name: /^Last name/ }), last);
  await user.type(screen.getByRole('textbox', { name: 'First name' }), first);
  await user.click(button('Add to the report'));
  await user.click(await screen.findByRole('button', { name: new RegExp(`Role of ${last}, ${first}`) }));
  await user.click(await screen.findByRole('option', { name: role }));
}
/** The match a duplicate check answers with, for the record on file. */
const match = (nameId: string, recordNumber: number, lastOrBusinessName: string) => ({
  action: 2,
  candidate: {
    strength: 2,
    score: 90,
    evidence: [],
    nameId,
    recordNumber,
    nameType: 'Person',
    lastOrBusinessName,
    firstName: 'Sam',
    middleName: null,
    dateOfBirth: null,
  },
});
const question = (ref: string, more: Record<string, unknown> = {}) => ({
  ref,
  matches: [],
  blocked: false,
  reasonRequired: false,
  reasonMissing: false,
  sameAsEntries: [],
  ...more,
});

beforeEach(() => {
  incidentReviewOn = true;
  types = [information];
  answers = [];
  second = () => ({});
  sent.length = 0;
  navigate.mockClear();
  secondSent.mockClear();
});

describe('the entry page', () => {
  it('has no accessibility finding, with a person typed in and with one on the list', async () => {
    const { container } = mount();
    await description();
    await addPerson('Roe', 'Sam');
    await user.click(button('Add somebody not identified'));
    expect((await axe(container)).violations).toEqual([]);
  });

  it('goes back to the list for a type that is no longer on, and to the blank report for a pattern without a page', async () => {
    const { unmount } = mount('gone');
    expect(await screen.findByText('Sent to /incidents/start')).toBeInTheDocument();
    unmount();
    types = [{ ...information, pattern: 'Theft' }];
    mount();
    expect(await screen.findByText('Sent to /incidents/new')).toBeInTheDocument();
  });

  it('offers the draft once, ten minutes after the first entry with nothing saved', async () => {
    mount();
    const box = await screen.findByRole('textbox', { name: 'Description' });
    vi.useFakeTimers();
    try {
      fireEvent.change(box, { target: { value: 'A wallet' } });
      act(() => vi.advanceTimersByTime(offerDraftAfterMs - 1));
      expect(screen.queryByText(/Nothing on this page is saved yet/)).not.toBeInTheDocument();
      act(() => vi.advanceTimersByTime(1));
      expect(screen.getByText(/Nothing on this page is saved yet/)).toBeInTheDocument();
    } finally {
      vi.useRealTimers();
    }
  });
});

describe('the questions of a refused save', () => {
  it('are asked on one screen, and the same report goes again with every answer', async () => {
    mount();
    await description();
    await addPerson('Roe', 'Sam');
    await addPerson('Roe', 'Samuel', 'Owner');
    await addPerson('Poe', 'Ann');
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: [
            question(body.people[0]?.ref ?? '', { matches: [match('n-9', 41, 'Roe')] }),
            question(body.people[1]?.ref ?? '', {
              matches: [match('n-8', 40, 'Roe')],
              reasonRequired: true,
              sameAsEntries: [{ ref: body.people[0]?.ref, action: 1 }],
            }),
          ],
          reports: [
            { incidentId: 'i7', recordNumber: 7, incidentNum: '26-000007', status: 'Open', sameCfsNumber: false },
          ],
        })(),
    ];
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('region', { name: 'Before this is saved: 3 questions' });
    expect(within(asked).getByRole('heading', { name: /Before this is saved/ })).toHaveFocus();
    // The page's own bar is gone: there is one way on, and one back.
    expect(screen.queryByRole('button', { name: 'Save and submit' })).not.toBeInTheDocument();

    // Nothing is sent while a question stands open, and each one says what it lacks.
    await user.click(within(asked).getByRole('button', { name: 'Save with these answers' }));
    expect(within(asked).getByText('3 still to answer.')).toBeInTheDocument();
    expect(sent).toHaveLength(1);

    await user.click(within(asked).getByRole('button', { name: /Use this one ?for Roe, Sam: No\. 41/ }));
    await user.click(within(asked).getByRole('checkbox', { name: 'Not the same: Roe, Samuel is somebody else' }));
    await user.type(within(asked).getByRole('textbox', { name: /How you know/ }), 'Spoke to both');
    await user.click(within(asked).getByRole('checkbox', { name: 'Not the same event as incident 26-000007' }));
    await user.click(within(asked).getByRole('button', { name: 'Save with these answers' }));

    await waitFor(() => expect(sent).toHaveLength(2));
    const [first, again] = sent;
    expect(again?.startKey).toBe(first?.startKey);
    expect(again?.people.map((p) => p.ref)).toEqual(first?.people.map((p) => p.ref));
    expect(again?.people[0]).toMatchObject({ nameId: 'n-9' });
    expect(again?.people[0]).not.toHaveProperty('new');
    expect(again?.people[1]).toMatchObject({
      new: { reviewedMatchNameIds: ['n-8'], notDuplicateReason: 'Spoke to both' },
      differentFromRefs: [first?.people[0]?.ref],
    });
    expect(again?.people[2]).toEqual(first?.people[2]);
    expect(again?.notTheSameReportAs).toEqual(['i7']);
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith(expect.objectContaining({ params: { incidentId: 'i1' } })),
    );
  });

  it('can only be answered with the record on file where the agency blocks the match', async () => {
    mount();
    await description();
    await addPerson('Roe', 'Sam');
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: [question(body.people[0]?.ref ?? '', { matches: [match('n-9', 41, 'Roe')], blocked: true })],
          reports: [],
        })(),
    ];
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('region', { name: 'Before this is saved: 1 question' });
    expect(within(asked).queryByRole('checkbox')).not.toBeInTheDocument();
    expect(within(asked).getByText(/files a match this strong as the record on file/)).toBeInTheDocument();
    // Back to the page: nothing was saved, and what was typed is there.
    await user.click(within(asked).getByRole('button', { name: 'Back to the page' }));
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('A wallet');
    expect(button('Save and submit')).toBeEnabled();
  });
});

describe('a refusal', () => {
  it('is shown at the part it names, and the report can be sent again', async () => {
    mount();
    await description();
    answers = [refuse(422, { code: 'narrative.too-long', detail: 'The narrative is too long.', part: 'narrative' })];
    await user.click(button(/^Save as draft/));
    const narrative = screen.getByRole('region', { name: 'Narrative' });
    expect(await within(narrative).findByText('The narrative is too long.')).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(sent[1]?.startKey).toBe(sent[0]?.startKey);
  });

  it('of a person is on their entry and goes when it is changed there', async () => {
    mount();
    await description();
    await addPerson('Poe', 'Ann');
    await addPerson('Roe', 'Sam');
    answers = [
      refuse(400, {
        code: 'validation',
        errors: { 'People[1].New.PrimaryPhone': ['Enter a phone number of 10 digits.'] },
      }),
    ];
    await user.click(button(/^Save as draft/));
    const who = screen.getByRole('region', { name: 'Who' });
    const wrong = await within(who).findByText('Enter a phone number of 10 digits.');
    expect(wrong.closest('li')).toHaveTextContent('Roe, Sam');

    // The entry before it taken off: the message stays with its own person.
    await user.click(within(who).getByRole('button', { name: /^Take off ?Poe, Ann/ }));
    expect(within(who).getByText('Enter a phone number of 10 digits.').closest('li')).toHaveTextContent('Roe, Sam');

    await user.click(within(who).getByRole('button', { name: /^Change ?Roe, Sam/ }));
    await user.type(within(who).getByRole('textbox', { name: 'Phone' }), '9725550100');
    await user.click(within(who).getByRole('button', { name: 'Keep the change' }));
    expect(within(who).queryByText('Enter a phone number of 10 digits.')).not.toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]?.people).toHaveLength(1);
    expect(sent[1]?.people[0]).toMatchObject({ ref: sent[0]?.people[1]?.ref, new: { primaryPhone: '9725550100' } });
  });
});

describe('the second request', () => {
  it('submits the saved report, or opens it where the agency does not review reports', async () => {
    const { unmount } = mount();
    await description();
    await user.click(button('Save and submit'));
    await waitFor(() => expect(navigate).toHaveBeenCalledWith(expect.objectContaining({ search: {} })));
    expect(secondSent).toHaveBeenCalledWith('/api/v1/incidents/{id}/review/submit', { approveNow: false });
    unmount();

    incidentReviewOn = false;
    secondSent.mockClear();
    mount();
    await description();
    await user.click(button('Save and open'));
    await waitFor(() => expect(secondSent).toHaveBeenCalledTimes(1));
    expect(secondSent.mock.calls[0]?.[0]).not.toContain('review');
  });

  it('refused, the report is saved: its draft opens for editing and nothing is sent twice', async () => {
    second = refuse(422, { code: 'incident.not-ready', detail: 'Add a location.' });
    mount();
    await description();
    await user.click(button('Save and submit'));
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith(
        expect.objectContaining({ params: { incidentId: 'i1' }, search: { edit: true } }),
      ),
    );
    expect(sent).toHaveLength(1);
    expect(secondSent).toHaveBeenCalledTimes(1);
  });
});

describe('a report an earlier try saved', () => {
  it('is named with its number and what it does not hold, and nothing more can be sent', async () => {
    mount();
    await description();
    await user.type(screen.getByRole('textbox', { name: /What you saw and did/ }), 'I took it in.');
    answers = [refuse(409, { code: 'report.already-started', incidentId: 'i1', recordNumber: 10101 })];
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText('Saved earlier as ID 10101')).toBeInTheDocument();
    expect(screen.getByText('the narrative as it is now')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open the report' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Save/ })).not.toBeInTheDocument();
  });

  it('that is no longer open to the officer is named and not linked to', async () => {
    mount();
    await description();
    answers = [() => ({ incident: null, recordNumber: 10101, linked: [], alreadyStarted: true })];
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText('Saved as ID 10101')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Open the report' })).not.toBeInTheDocument();
  });
});

describe('who', () => {
  it('a person typed in and not added holds the save, with the reason, until they are added or put away', async () => {
    mount();
    await description();
    await user.click(button('Add a person who is not on file'));
    // Open with nothing typed, it holds nothing.
    await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Roe');
    await user.click(button(/^Save as draft/));
    const why = await screen.findByText(/this person is not on the report/);
    await waitFor(() => expect(why).toHaveFocus());
    expect(sent).toHaveLength(0);

    await user.click(button('Don’t add'));
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.people).toEqual([]);
  });

  it('leaves the keyboard’s Save working in the fields of a person', async () => {
    mount();
    await description();
    await user.click(button('Add a person who is not on file'));
    await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Roe');
    await user.keyboard('{Alt>}s{/Alt}');
    expect(await screen.findByText(/this person is not on the report/)).toBeVisible();
    expect(sent).toHaveLength(0);
  });

  it('asks for the role of each person who has none', async () => {
    mount();
    await description();
    for (const last of ['Poe', 'Roe']) {
      await user.click(button('Add a person who is not on file'));
      await user.type(screen.getByRole('textbox', { name: /^Last name/ }), last);
      await user.click(button('Add to the report'));
    }
    await user.click(button(/^Save as draft/));
    expect(await screen.findAllByText('Choose a role, or take this person off.')).toHaveLength(2);
    expect(sent).toHaveLength(0);
  });

  it('takes somebody not identified, as they were described', async () => {
    mount();
    await description();
    await user.click(button('Add somebody not identified'));
    await user.type(screen.getByRole('textbox', { name: /Estimated age, from/ }), '200');
    await user.click(button('Add to the report'));
    expect(screen.getAllByText(/must be between 0 and 120/).length).toBeGreaterThan(0);
    await user.clear(screen.getByRole('textbox', { name: /Estimated age, from/ }));
    // Enter in one of the fields adds the person; it never saves the report.
    await user.type(screen.getByRole('textbox', { name: /Estimated age, from/ }), '20{Enter}');
    expect(sent).toHaveLength(0);
    await user.click(await screen.findByRole('button', { name: /Role of Unidentified person/ }));
    await user.click(await screen.findByRole('option', { name: 'Witness' }));
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.people[0]).toMatchObject({
      new: { isUnidentified: true },
      roles: [{ roleId: 'r-witness', estimatedAgeLow: 20 }],
    });
  });
});

describe('the narrative', () => {
  it('starts from a template, whose kind goes with it', async () => {
    mount();
    await description();
    await user.click(await screen.findByRole('button', { name: /Start from a template/ }));
    await user.click(await screen.findByRole('option', { name: /Statement taken/ }));
    await user.click(button('Insert template'));
    expect(screen.getByRole('textbox', { name: /What you saw and did/ })).toHaveValue('Who:\nWhat they said:');
    expect(screen.getByText(/Kind of narrative/)).toHaveTextContent('Kind of narrative: Statement, from the template.');
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.narrative).toMatchObject({ content: 'Who:\nWhat they said:', kindId: 'k-statement' });
  });
});
