// The entry page of a type (roadmap 4.13, entry by type, E9, E11 and E19 to E23): what startRequest.ts cannot reach. The
// questions of a refused save on one screen and the same report sent again with the answers, a refusal at the part it
// names, a second request that is refused after the report was saved, and a person typed in who holds the save.
import { useState, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

const navigate = vi.fn(() => Promise.resolve());
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to, target }: { children: ReactNode; to: string; target?: string }) => (
    <a href={`/app${to}`} target={target}>
      {children}
    </a>
  ),
  Navigate: ({ to }: { to: string }) => <p>Sent to {to}</p>,
  useNavigate: () => navigate,
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: (move: unknown) => boolean }) => {
    const [asked, setAsked] = useState(false);
    asksBeforeLeaving = () => shouldBlockFn({});
    pressLink = () => act(() => setAsked(shouldBlockFn({})));
    return asked ? { status: 'blocked', reset: () => setAsked(false), proceed: vi.fn() } : { status: 'idle' };
  },
}));
/** Whether leaving the page as it stands asks first. */
let asksBeforeLeaving = () => false;
/** Somebody presses a link away from the page: it asks first where something would be lost. */
let pressLink: () => void = () => undefined;
let withheld: string[] = [];
vi.mock('../../../auth/session', async (original) => ({
  ...(await original<typeof import('../../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: (_: unknown, permission: string) => !withheld.includes(permission),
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
const call = {
  id: 'c1',
  callNumber: '26-C100',
  callReceivedUtc: '2026-12-20T20:30:00Z',
  callType: 'Found property',
  address: null,
  hasCaller: false,
  hasRemarks: false,
  units: [],
};
const saved = { id: 'i1', recordNumber: 10101, details: { incidentNum: '26-004600', description: 'A wallet' } };
interface Body {
  startKey: string;
  entryTypeId: string | null;
  fromCallId: string | null;
  people: { ref: string; nameId?: string; new?: Record<string, unknown>; differentFromRefs: string[] }[];
  notTheSameReportAs: string[];
  narrative: { content: string; kindId: string | null } | null;
}
let types = [information];
let typesFail = false;
/** What the save answers, one after the other; each is given the body it was sent. */
let answers: ((body: Body) => unknown)[] = [];
let second: () => unknown = () => ({});
/** What reading the report by itself answers. */
let readReport: () => unknown = () => ({ data: saved });
const sent: Body[] = [];
const secondSent = vi.fn();
const answer = (data: unknown) => Promise.resolve({ data });
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init?: { params?: { path?: { type?: string } } }) => {
      if (path === '/api/v1/entry-types/for-entry')
        return typesFail ? Promise.reject(new Error('away')) : answer({ types });
      if (path === '/api/v1/calls/{id}') return answer(call);
      if (path === '/api/v1/incidents/{id}') return Promise.resolve().then(readReport);
      if (path.startsWith('/api/v1/narrative-templates')) return answer(templates);
      if (path.startsWith('/api/v1/picklists')) {
        const type = init?.params?.path?.type;
        if (type === 'NameInvolvementRole') return answer(roles);
        if (type === 'Sex') return answer([{ id: 's-m', value: 'M', label: 'Male', isActive: true }]);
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
const { recentForm } = await import('../../../test/recentFields');

const refuse = (status: number, problem: Record<string, unknown>) => () => {
  throw new ApiProblem(status, { status, ...problem });
};
let client: QueryClient;
const mount = (typeId = 't1', callId?: string) => {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <EntryScreen typeId={typeId} callId={callId} />
    </QueryClientProvider>,
  );
};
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
  typesFail = false;
  withheld = [];
  answers = [];
  second = () => ({});
  readReport = () => ({ data: saved });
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
    types = [{ ...information, pattern: 'SomethingNew' }];
    mount();
    expect(await screen.findByText('Sent to /incidents/new')).toBeInTheDocument();
  });

  it('stays, with what is typed, when the list is read again and fails, or no longer has the type', async () => {
    mount();
    await description();
    typesFail = true;
    await act(() => client.refetchQueries({ queryKey: ['entry-types'] }));
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('A wallet');
    typesFail = false;
    types = [];
    await act(() => client.refetchQueries({ queryKey: ['entry-types'] }));
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('A wallet');
  });

  it('is not for somebody who may read reports and not start one', async () => {
    withheld = ['incident.write'];
    mount();
    expect(await screen.findByText(/You can read incident reports but not start one/)).toBeInTheDocument();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
  });

  it('offers only the ways to add somebody that the officer’s roles allow', async () => {
    withheld = ['name.write'];
    const { unmount } = mount();
    await description();
    expect(screen.getByLabelText(/Find a person on file/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Add / })).not.toBeInTheDocument();
    unmount();
    withheld = ['name.read'];
    mount();
    await description();
    expect(screen.getByText(/don’t let you search the names on file/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Add / })).not.toBeInTheDocument();
  });

  it('takes no person and no narrative from somebody whose roles may not put them on a report', async () => {
    withheld = ['records.write'];
    mount();
    await description();
    expect(screen.getByText(/don’t let you put people or a narrative on a report/)).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Who' })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /What you saw and did/ })).not.toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect([sent[0]?.people, sent[0]?.narrative]).toEqual([[], null]);
  });

  it('keeps the keyboard’s place when a role or the type’s charge is taken off', async () => {
    types = [{ ...information, putsChargeOn: true, charges: [{ id: 'c-1', name: 'Found property', statute: '' }] }];
    mount();
    await description();
    await addPerson('Doe', 'Jane');
    await user.click(button('Take the role Witness from Doe, Jane'));
    await waitFor(() => expect(button(/Role of Doe, Jane/)).toHaveFocus());
    await user.click(button(/^Take off\s*Found property/));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Charges' })).toHaveFocus());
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
    await user.click(within(asked).getByRole('button', { name: 'Save as draft with these answers' }));
    expect(within(asked).getByText('3 still to answer.')).toBeInTheDocument();
    expect(sent).toHaveLength(1);

    await user.click(within(asked).getByRole('button', { name: /Use this one ?for Roe, Sam: No\. 41/ }));
    await user.click(within(asked).getByRole('checkbox', { name: 'Not the same: Roe, Samuel is somebody else' }));
    await user.type(within(asked).getByRole('textbox', { name: /How you know/ }), 'Spoke to both');
    await user.click(within(asked).getByRole('checkbox', { name: 'Not the same event as incident 26-000007' }));
    await user.click(within(asked).getByRole('button', { name: 'Save as draft with these answers' }));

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

describe('back to the page from the questions', () => {
  it('goes to a part that is shown: when and where, for somebody asked about reports alone', async () => {
    withheld = ['records.write'];
    mount();
    await description();
    answers = [
      refuse(409, {
        code: 'report.possible-duplicates',
        people: [],
        reports: [
          { incidentId: 'i-7', incidentNum: '26-000007', recordNumber: 7, status: 'Draft', sameCfsNumber: true },
        ],
      }),
    ];
    await user.click(button(/^Save as draft/));
    await user.click(await screen.findByRole('button', { name: 'Back to the page' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'When and where' })).toHaveFocus());
  });
});

describe('the answers to a question', () => {
  const asks =
    (index: number, ...matches: ReturnType<typeof match>[]) =>
    (body: Body) =>
      refuse(409, {
        code: 'report.possible-duplicates',
        people: [question(body.people[index]?.ref ?? '', { matches })],
        reports: [],
      })();
  const notTheSame = () => screen.findByRole('checkbox', { name: 'Not the same: Roe, Sam is somebody else' });

  it('are asked for afresh when a record that was not shown before comes back', async () => {
    mount();
    await description();
    await addPerson('Roe', 'Sam');
    answers = [asks(0, match('n-9', 41, 'Roe')), asks(0, match('n-9', 41, 'Roe'), match('n-77', 77, 'Roe'))];
    await user.click(button(/^Save as draft/));
    await user.click(await notTheSame());
    await user.click(button('Save as draft with these answers'));
    await waitFor(() => expect(sent).toHaveLength(2));
    await screen.findByRole('button', { name: /No\. 77/ });
    expect(await notTheSame()).not.toBeChecked();
    await user.click(button('Save as draft with these answers'));
    expect(sent).toHaveLength(2);
  });

  it('are not taken once the person they are about is typed again: the questions close', async () => {
    mount();
    await description();
    await addPerson('Roe', 'Sam');
    answers = [asks(0, match('n-9', 41, 'Roe'))];
    await user.click(button(/^Save as draft/));
    await user.click(await notTheSame());
    await user.click(button(/^Change ?Roe, Sam/));
    fireEvent.change(screen.getByLabelText('Date of birth'), { target: { value: '1990-04-02' } });
    await user.click(button('Keep the change'));
    expect(screen.queryByRole('region', { name: /^Before this is saved/ })).not.toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]?.people[0]?.new).toMatchObject({ dateOfBirth: '1990-04-02', reviewedMatchNameIds: [] });
  });

  it('do not reach the save past somebody added without a role meanwhile', async () => {
    mount();
    await description();
    await addPerson('Roe', 'Sam');
    answers = [asks(0, match('n-9', 41, 'Roe'))];
    await user.click(button(/^Save as draft/));
    await user.click(await notTheSame());
    await user.click(button('Add a person who is not on file'));
    await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Poe');
    await user.click(button('Add to the report'));
    await user.click(button('Save as draft with these answers'));
    expect(await screen.findByText('Choose a role, or take this person off.')).toBeInTheDocument();
    expect(sent).toHaveLength(1);
  });

  it('say to take one off, and nothing else, where two new people have to be one', async () => {
    mount();
    await description();
    await addPerson('Roe', 'Sam');
    await addPerson('Roe', 'Samuel');
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: [
            question(body.people[1]?.ref ?? '', {
              blocked: true,
              sameAsEntries: [{ ref: body.people[0]?.ref, action: 3 }],
            }),
          ],
          reports: [],
        })(),
    ];
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('region', { name: 'Before this is saved: 1 question' });
    await user.click(within(asked).getByRole('button', { name: 'Save as draft with these answers' }));
    expect(within(asked).getByText(/go back to the page and take one of the two off/)).toBeInTheDocument();
    expect(within(asked).queryByText(/record on file: use it|say it is somebody else/)).not.toBeInTheDocument();
    // One of the two taken off, there is nothing left to ask.
    await user.click(button(/^Take off ?Roe, Samuel/));
    expect(screen.queryByRole('region', { name: /^Before this is saved/ })).not.toBeInTheDocument();
  });
});

describe('a refusal', () => {
  it('that names no part takes the focus, also when it answers a question’s save', async () => {
    mount();
    await description();
    answers = [refuse(503, { code: 'server-error', title: 'Away' })];
    await user.click(button(/^Save as draft/));
    const said = await screen.findByText('The report may have been saved');
    await waitFor(() => expect(document.activeElement).toContainElement(said));
  });

  it('of a field is on the field and in the summary, by the validators’ names', async () => {
    mount();
    await description();
    answers = [
      refuse(400, {
        code: 'validation',
        errors: { 'Details.Description': ['Too long.'], 'When.OccurredTo': ['It ends before it starts.'] },
      }),
    ];
    await user.click(button(/^Save as draft/));
    expect(await screen.findByRole('textbox', { name: 'Description' })).toHaveAccessibleDescription(/Too long\./);
    const summary = screen.getByRole('link', { name: /Too long\./ }).closest('ul') as HTMLElement;
    expect(within(summary).getByRole('link', { name: /It ends before it starts\./ })).toHaveAttribute(
      'href',
      '#entry-occurredTo',
    );
  });

  it('of a clash in the save does not say that somebody else saved this new report', async () => {
    mount();
    await description();
    answers = [refuse(409, { code: 'concurrency', title: 'Conflict', detail: 'Send it again.' })];
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText('Send it again.')).toBeInTheDocument();
    expect(screen.getByText('Not saved')).toBeInTheDocument();
    expect(screen.queryByText(/Someone saved this record/)).not.toBeInTheDocument();
  });

  it('of one person by their place in the request is on their entry', async () => {
    mount();
    await description();
    await addPerson('Poe', 'Ann');
    await addPerson('Roe', 'Sam');
    answers = [refuse(422, { code: 'not-found', detail: 'Name record not found.', part: 'people[1]' })];
    await user.click(button(/^Save as draft/));
    const entry = (await screen.findByText('Name record not found.')).closest('li');
    expect(entry).toHaveTextContent('Roe, Sam');
    await waitFor(() => expect(entry).toHaveFocus());
  });

  it('of a type switched off since offers the save without it, and nothing typed is lost', async () => {
    mount();
    await description();
    answers = [refuse(422, { code: 'incident.entry-type.off', detail: 'It is switched off.', part: 'report' })];
    await user.click(button(/^Save as draft/));
    await user.click(await screen.findByRole('button', { name: 'Save as a draft without the type' }));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[0]?.entryTypeId).toBe('t1');
    expect(sent[1]).toMatchObject({ startKey: sent[0]?.startKey, entryTypeId: null, description: 'A wallet' });
  });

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
        detail: 'One or more fields are not valid.',
        errors: { 'People[1].New.PrimaryPhone': ['Enter a phone number of 10 digits.'] },
      }),
    ];
    await user.click(button(/^Save as draft/));
    const who = screen.getByRole('region', { name: 'Who' });
    const wrong = await within(who).findByText('Enter a phone number of 10 digits.');
    expect(wrong.closest('li')).toHaveTextContent('Roe, Sam');
    expect(screen.queryByText(/needs attention/)).not.toBeInTheDocument();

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

  it('refused for what the report lacks, its draft opens for editing, which lists that', async () => {
    second = refuse(422, { code: 'incident.incomplete', detail: 'Before you submit this incident, add a location.' });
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

describe('a report that was saved and not sent on', () => {
  const lose = () => {
    throw new Error('away');
  };
  it.each([
    [
      'another refusal',
      refuse(403, { code: 'forbidden', detail: 'You can’t submit it.' }),
      'Saved as incident 26-004600, but not submitted for review',
      'It is a draft. You can’t submit it.',
    ],
    [
      'a lost connection, which leaves it open whether it was',
      lose,
      'Saved as incident 26-004600, and it may have been submitted for review',
      'No answer came back to that step.',
    ],
    [
      'an error of the server, which leaves it open too',
      refuse(504, {}),
      'Saved as incident 26-004600, and it may have been submitted for review',
      'No answer came back to that step.',
    ],
  ])('says so, and why, after %s', async (_, refusal, title, why) => {
    second = refusal;
    mount();
    await description();
    await user.click(button('Save and submit'));
    const said = await screen.findByText(title);
    expect(screen.getByText(new RegExp(why))).toBeInTheDocument();
    await waitFor(() => expect(document.activeElement).toContainElement(said));
    expect(screen.getByRole('link', { name: 'Open the report' })).not.toHaveAttribute('target');
    expect(screen.queryByText(/Nothing is saved until/)).not.toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
    expect(sent).toHaveLength(1);
    expect(asksBeforeLeaving()).toBe(false);
  });
});

describe('a save with no answer', () => {
  const lose = () => {
    throw new Error('away');
  };
  it.each([
    ['the connection', lose, /could not be reached, or its answer was lost/],
    ['a gateway', refuse(504, {}), /went wrong on the server before it answered/],
    ['the server', refuse(500, { code: 'server-error', title: 'Error', traceId: 'abc-1' }), /Reference: abc-1/],
    ['an empty answer', () => undefined, /its answer was lost/],
  ])('lost by %s is never told as not saved, and the same press again sends the same report', async (_, how, why) => {
    mount();
    await description();
    await addPerson('Doe', 'Jane');
    answers = [how];
    await user.click(button(/^Save as draft/));
    const said = await screen.findByText('The report may have been saved');
    expect(said.closest('[tabindex="-1"]')).toHaveTextContent(why);
    expect(screen.queryByText(/Not saved|not saved anywhere/)).not.toBeInTheDocument();
    pressLink();
    const asked = await screen.findByRole('alertdialog', { name: 'Leave this page?' });
    expect(asked).toHaveTextContent('The report may have been saved: no answer came back.');
    await user.click(within(asked).getByRole('button', { name: 'Cancel' }));

    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]).toEqual(sent[0]);
    await waitFor(() => expect(navigate).toHaveBeenCalledTimes(1));
  });

  it('that carried answers to questions goes again with them', async () => {
    mount();
    await description();
    await addPerson('Roe', 'Sam');
    answers = [
      (body) =>
        refuse(409, {
          code: 'report.possible-duplicates',
          people: [question(body.people[0]?.ref ?? '', { matches: [match('n-9', 9, 'Roe')] })],
        })(),
      lose,
    ];
    await user.click(button(/^Save as draft/));
    await user.click(await screen.findByRole('checkbox', { name: /^Not the same/ }));
    await user.click(button('Save as draft with these answers'));
    await screen.findByText('The report may have been saved');
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(3));
    expect(sent[2]).toEqual(sent[1]);
    expect(sent[2]?.people[0]?.new).toMatchObject({ reviewedMatchNameIds: ['n-9'] });
  });
});

describe('leaving the page', () => {
  it('says that nothing is saved where nothing was sent', async () => {
    mount();
    await description();
    pressLink();
    const asked = await screen.findByRole('alertdialog', { name: 'Leave without saving the report?' });
    expect(asked).toHaveTextContent('What you entered here is not saved anywhere.');
  });

  it.each([
    ['is refused', refuse(403, { detail: 'Not today.' }), () => ({}), 'Not today.'],
    [
      'saved a report that could not be sent on',
      () => ({ incident: saved, recordNumber: 10101, linked: [] }),
      refuse(403, { code: 'forbidden', detail: 'You can’t submit it.' }),
      'You can’t submit it.',
    ],
  ])('asked about while a save runs gives way to how it ended, where it %s', async (_, first, then, why) => {
    let finish: () => void = () => undefined;
    second = then;
    answers = [() => new Promise<void>((resolve) => (finish = resolve)).then(first)];
    mount();
    await description();
    await user.click(button('Save and submit'));
    await waitFor(() => expect(sent).toHaveLength(1));
    pressLink();
    const asked = await screen.findByRole('alertdialog', { name: 'Leave this page?' });
    expect(asked).toHaveTextContent('The report is being saved now. Stay to see that it was.');
    await act(async () => finish());
    const said = await screen.findByText(new RegExp(why));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    await waitFor(() => expect(document.activeElement).toContainElement(said));
  });
});

describe('while a save runs', () => {
  it('the fields are closed, so the report holds all that is on the page, and open again where it is refused', async () => {
    mount();
    await description();
    await addPerson('Doe', 'Jane');
    const closed = () => screen.getByRole('textbox', { name: 'Description' }).closest('[inert]') !== null;
    let refuseIt: (why: unknown) => void = () => undefined;
    answers = [() => new Promise((_, reject) => (refuseIt = reject))];
    expect(closed()).toBe(false);
    await user.click(button('Save and submit'));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(closed()).toBe(true);
    expect(screen.getByText('Saving…', { selector: '[role="status"]' })).toBeInTheDocument();

    // The focus waits for the fields: a closed entry would not take it.
    await act(async () =>
      refuseIt(new ApiProblem(403, { status: 403, detail: 'Not her.', part: 'people[0]' } as never)),
    );
    await waitFor(() => expect(closed()).toBe(false));
    await waitFor(() => expect(document.activeElement).toHaveTextContent(/Doe, Jane.*Not her\./));
  });

  it('they stay closed through the second request, and are gone where the save ends in a message', async () => {
    let refuseIt: (why: unknown) => void = () => undefined;
    second = () => new Promise((_, reject) => (refuseIt = reject));
    mount();
    await description();
    await user.click(button('Save and submit'));
    await waitFor(() => expect(secondSent).toHaveBeenCalledTimes(1));
    expect(screen.getByRole('textbox', { name: 'Description' }).closest('[inert]')).not.toBeNull();
    await act(async () => refuseIt(new Error('away')));
    expect(await screen.findByText(/^Saved as incident 26-004600/)).toBeInTheDocument();
    // Nothing more is saved from this page, so it takes nothing more in.
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
  });
});

describe('a place from the Recent panel', () => {
  it('goes to the location while the page takes entries, and not while a save runs or after it', async () => {
    const recent = recentForm();
    client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(<QueryClientProvider client={client}>{recent.around(<EntryScreen typeId="t1" />)}</QueryClientProvider>);
    await description();
    expect(recent.offers('place')).toHaveLength(1);
    let refuseIt: (why: unknown) => void = () => undefined;
    second = () => new Promise((_, reject) => (refuseIt = reject));
    await user.click(button('Save and submit'));
    await waitFor(() => expect(secondSent).toHaveBeenCalledTimes(1));
    expect(recent.offers('place')).toHaveLength(0);
    await act(async () => refuseIt(new Error('away')));
    await screen.findByText(/^Saved as incident 26-004600/);
    expect(recent.offers('place')).toHaveLength(0);
  });
});

describe('a report started from a call', () => {
  it('goes with the call', async () => {
    mount('t1', 'c1');
    expect(await screen.findByText(/From call 26-C100/)).toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]?.fromCallId).toBe('c1');
  });
});

describe('a report an earlier try saved', () => {
  const alreadyStarted = refuse(409, { code: 'report.already-started', incidentId: 'i1', recordNumber: 10101 });
  const lose = () => {
    throw new Error('away');
  };
  /** Saved with one person, its answer lost; then the page goes on, with that person off and a narrative added. */
  const saveAgain = async (again: string | RegExp = /^Save as draft/) => {
    mount();
    await description();
    await addPerson('Doe', 'Jane');
    answers = [lose, alreadyStarted];
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
    await user.click(await screen.findByRole('button', { name: /^Take off\s*Doe, Jane/ }));
    await user.type(screen.getByRole('textbox', { name: /What you saw and did/ }), 'I took it in.');
    await user.click(button(again));
    return (await screen.findByText('Saved earlier as ID 10101')).closest('[tabindex="-1"]') as HTMLElement;
  };
  const changes = (message: HTMLElement) =>
    within(message)
      .getAllByRole('listitem')
      .map((li) => li.textContent);

  it('is named with its number and each change to make on it, also who was taken off since', async () => {
    const message = await saveAgain();
    expect(changes(message)).toEqual(['Doe, Jane (new): take them off', 'Narrative']);
    // The changes are on this page alone: the report opens beside it, and leaving asks.
    expect(within(message).getByRole('link', { name: /Open the report/ })).toHaveAttribute('target', '_blank');
    expect(asksBeforeLeaving()).toBe(true);
    expect(screen.getByRole('textbox', { name: /What you saw and did/ })).toHaveValue('I took it in.');
    expect(screen.queryByRole('button', { name: /^Save/ })).not.toBeInTheDocument();
  });

  it('still names the changes where it is no longer open to the officer, and does not link to it', async () => {
    readReport = refuse(404, {});
    const message = await saveAgain();
    expect(message).toHaveTextContent('The report is no longer open to you.');
    expect(message).toHaveTextContent('to somebody who can open it');
    expect(changes(message)).toEqual(['Doe, Jane (new): take them off', 'Narrative']);
    expect(within(message).queryByRole('link')).not.toBeInTheDocument();
    expect(asksBeforeLeaving()).toBe(true);
  });

  it('says that it was not submitted, where that was asked for', async () => {
    const message = await saveAgain('Save and submit');
    expect(message).toHaveTextContent('It was not submitted for review from here.');
    expect(secondSent).not.toHaveBeenCalled();
  });

  it.each([
    ['was lost', lose],
    ['was one too many', refuse(429, { code: 'rate-limited' })],
  ])('is linked to where the read %s, which says nothing about who may open it', async (_, read) => {
    readReport = read;
    const message = await saveAgain();
    expect(message).not.toHaveTextContent('not submitted');
    expect(message).not.toHaveTextContent('no longer open');
    expect(within(message).getByRole('link', { name: /Open the report/ })).toBeInTheDocument();
  });

  it('that is no longer open to the officer is named and not linked to', async () => {
    mount();
    await description();
    answers = [() => ({ incident: null, recordNumber: 10101, linked: [], alreadyStarted: true })];
    await user.click(button('Save and submit'));
    expect(await screen.findByText('Saved as ID 10101')).toBeInTheDocument();
    expect(screen.getByText(/deleted or restricted since/)).toHaveTextContent(
      'It was not submitted for review from here.',
    );
    expect(screen.queryByRole('link', { name: /Open the report/ })).not.toBeInTheDocument();
  });

  it('by somebody whose roles don’t let them open reports is named, with that and who was found on file', async () => {
    withheld = ['incident.read'];
    mount();
    await description();
    await addPerson('Doe', 'Jane');
    answers = [
      (body) => ({
        incident: null,
        recordNumber: 10101,
        linked: [{ ref: body.people[0]?.ref, nameRecordNumber: 77, detailsNotKept: ['Phone'] }],
      }),
    ];
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText(/Your roles don’t let you open reports/)).toBeInTheDocument();
    expect(screen.queryByText(/deleted or restricted/)).not.toBeInTheDocument();
    expect(screen.getByText(/that record was used/)).toHaveTextContent(
      /Doe, Jane is on file as name No\. 77.*Not kept from what you typed: Phone/,
    );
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

  it('warns before a save that would leave out text typed in the charge box', async () => {
    mount();
    await description();
    await user.click(button(/Charges$/));
    await user.type(await screen.findByRole('combobox', { name: 'Add an offense' }), 'x');
    await user.tab();
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' });
    expect(asked).toHaveTextContent('“Add an offense”');
    expect(sent).toHaveLength(0);
    await user.click(screen.getByRole('button', { name: 'Save without it' }));
    await waitFor(() => expect(sent).toHaveLength(1));
  });

  it('warns before a save that would leave out text typed in the search boxes', async () => {
    mount();
    await description();
    await user.type(screen.getByRole('combobox', { name: /^Location/ }), '100 Main');
    await user.tab();
    await user.type(screen.getByRole('combobox', { name: /^Find a person on file/ }), 'Roe');
    await user.tab();
    await user.click(button(/^Save as draft/));
    const asked = await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' });
    expect(asked).toHaveTextContent('“Location” and “Find a person on file”');
    expect((await axe(asked)).violations).toEqual([]);
    await user.click(button('Go back'));
    await waitFor(() => expect(screen.getByRole('combobox', { name: /^Location/ })).toHaveFocus());
    expect(sent).toHaveLength(0);

    await user.click(button(/^Save as draft/));
    await user.click(await screen.findByRole('button', { name: 'Save without it' }));
    await waitFor(() => expect(sent).toHaveLength(1));
  });

  it('empties the name box once a new person is added from what was typed in it', async () => {
    mount();
    await description();
    await user.type(screen.getByRole('combobox', { name: /^Find a person on file/ }), 'Roe, Sam');
    await user.tab();
    await user.click(button('Add a person who is not on file'));
    await user.click(button('Add to the report'));
    await user.click(await screen.findByRole('button', { name: /Role of Roe, Sam/ }));
    await user.click(await screen.findByRole('option', { name: 'Witness' }));
    expect(screen.getByRole('combobox', { name: /^Find another person on file/ })).toHaveValue('');
    await user.click(button(/^Save as draft/));
    await waitFor(() => expect(sent).toHaveLength(1));
  });

  it('goes on with what was pressed, and asks again only after typing', async () => {
    mount();
    await description();
    const box = () => screen.getByRole('combobox', { name: /^Location/ });
    await user.type(box(), '100 Main');
    await user.tab();
    answers = [refuse(400, { errors: { description: ['Too short.'] } })];
    await user.click(button(/^Save and submit/));
    await user.click(await screen.findByRole('button', { name: 'Save without it' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    // Refused: the same press again is not warned about twice, and it still submits.
    await user.click(await screen.findByRole('button', { name: /^Save and submit/ }));
    await waitFor(() => expect(secondSent).toHaveBeenCalled());
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('asks again once the box is typed in', async () => {
    mount();
    await description();
    const box = () => screen.getByRole('combobox', { name: /^Location/ });
    await user.type(box(), '100 Main');
    await user.tab();
    answers = [refuse(400, { errors: { description: ['Too short.'] } })];
    await user.click(button(/^Save as draft/));
    await user.click(await screen.findByRole('button', { name: 'Save without it' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    await user.type(box(), 's{Backspace}');
    await user.tab();
    await user.click(await screen.findByRole('button', { name: /^Save as draft/ }));
    expect(await screen.findByRole('alertdialog')).toHaveTextContent('“Location”');
    expect(sent).toHaveLength(1);
  });

  it('keeps what was typed for somebody else while a new person was being added', async () => {
    mount();
    await description();
    await user.click(button('Add a person who is not on file'));
    await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Roe');
    await user.type(screen.getByRole('combobox', { name: /^Find a person on file/ }), 'Poe');
    await user.tab();
    await user.click(button('Add to the report'));
    expect(screen.getByRole('combobox', { name: /^Find another person on file/ })).toHaveValue('Poe');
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

  it('says how somebody not identified was described, in the words chosen', async () => {
    mount();
    await description();
    await user.click(button('Add somebody not identified'));
    await user.click(await screen.findByRole('button', { name: /Sex/ }));
    await user.click(await screen.findByRole('option', { name: 'Male' }));
    await user.type(screen.getByRole('textbox', { name: /Height/ }), '510');
    await user.click(button('Add to the report'));
    expect(await screen.findByText('Male, 5\'10"')).toBeInTheDocument();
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
