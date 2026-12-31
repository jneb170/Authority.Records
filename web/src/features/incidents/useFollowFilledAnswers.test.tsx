// The untouched filled-in answers of a draft follow what is saved after them (roadmap 4.13, entry by type, E13): what the
// screen sends after a save, when it sends nothing, one at a time, and what it says. The rules are entry/follow.test.ts's.
import { useState } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import { incidentKeys, type Incident } from './api';
import type { IncidentNibrs } from './nibrs/api';
import { emptyNibrs, lists } from './nibrs/testLists';
import { useFollowFilledAnswers, type FollowFilledAnswers, type FollowPlace } from './useFollowFilledAnswers';

const post = vi.hoisted(() => vi.fn());
const readNibrs = vi.fn();
const readPlace = vi.fn();
const readLists = vi.fn();
let view: IncidentNibrs;
/** The kind of each place on file. */
const kinds: Record<string, string | null> = {};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { POST: post },
  unwrap: (call: () => Promise<unknown>) => call(),
}));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  locationQuery: (id: string) => ({
    queryKey: ['locations', id],
    queryFn: () => {
      readPlace(id);
      if (!(id in kinds)) throw new ApiProblem(404, { title: 'Not found', status: 404, code: 'not-found' });
      return { premiseTypeCode: kinds[id] };
    },
  }),
}));
vi.mock('./nibrs/api', async (original) => ({
  ...(await original<typeof import('./nibrs/api')>()),
  incidentNibrsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'nibrs'],
    queryFn: () => {
      readNibrs();
      return view;
    },
  }),
  nibrsCodeListsQuery: () => ({ queryKey: ['nibrs-code-lists'], queryFn: () => readLists() }),
}));

/** An attempt at 1 Elm (a home) with nothing taken and nobody seen, each of those answers filled in. */
const attempt = (
  over: Partial<IncidentNibrs> = {},
  attemptedCompleted = 'A',
  propertyLoss: string | null = '1',
): IncidentNibrs =>
  emptyNibrs({
    offenses: [
      {
        id: 'o1',
        offenseCode: '23F',
        offenseName: 'Theft From Motor Vehicle',
        crimeAgainst: 'Property',
        details: {
          attemptedCompleted,
          offenderSuspectedOfUsing: ['N'],
          biasMotivations: ['88'],
          locationType: '20',
        },
        propertyLoss,
        propertyLossDerived: null,
        drugTypesNotSeized: [],
      },
    ],
    offenders: [
      {
        id: 'f1',
        sequenceNumber: 0,
        sequenceLabel: '00',
        isUnknown: true,
        nameDisplay: null,
        nameRecordNumber: null,
        details: {},
      },
    ],
    filledAnswers: {
      answers: ['7', '14', '8', '9'].map((answer) => ({ answer, entryId: 'o1', kind: 'FromEntries' })),
      checkedOnUtc: null,
      checkedBy: null,
      checkedAs: null,
    },
    ...over,
  });
const laptopTaken = {
  withheld: false,
  drugPriority: null,
  segments: [{ lossType: '7', descriptions: [{ code: '07' }] }],
} as unknown as IncidentNibrs['property'];
const nowCompleted = {
  incidentId: 'inc-1',
  versionBefore: 'v2',
  version: 'v3',
  answers: [
    { answer: '7', entryId: 'o1', outcome: 'Followed', value: 'C' },
    { answer: '14', entryId: 'o1', outcome: 'Followed', value: null },
  ],
};
const requests = () => post.mock.calls.map((c) => c[1] as { params: unknown; body: { answers: unknown[] } });
const sent = () => requests().map((r) => r.body.answers);

let hook: FollowFilledAnswers;
const moved = vi.fn();
function mount({ status = 'Draft', permissions = ['incident.write', 'location.read'], locationId = 'elm' } = {}) {
  const incident = { id: 'inc-1', status, version: 'v2', locationId } as unknown as Incident;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const user = { userId: 'me', permissions, roles: [] } as unknown as CurrentUser;
  const invalidated = vi.spyOn(client, 'invalidateQueries');
  function Screen() {
    const [record] = useState(incident);
    hook = useFollowFilledAnswers(record, user, moved);
    return (['report', 'property', 'nibrs'] as FollowPlace[]).map((at) => (
      <div key={at} data-testid={at}>
        {hook.notice(at)}
      </div>
    ));
  }
  render(
    <QueryClientProvider client={client}>
      <Screen />
    </QueryClientProvider>,
  );
  return { client, invalidated, incident };
}
const follow = async (at: FollowPlace, placeBefore?: string | null, read?: Promise<unknown>) => {
  let inStep: boolean | undefined;
  await act(async () => {
    inStep = await hook.follow(at, placeBefore, read);
  });
  return inStep;
};

beforeEach(() => {
  view = attempt();
  Object.assign(kinds, { elm: '20', road: '13', field: null });
  for (const fn of [post, readNibrs, readPlace, readLists, moved]) fn.mockReset();
  readLists.mockImplementation(async () => lists);
  post.mockResolvedValue(nowCompleted);
});

it('sends what an item taken changes as one request, tells the screen both versions, and says what followed there', async () => {
  const { invalidated } = mount();
  view = attempt({ property: laptopTaken });

  expect(await follow('property')).toBe(true);

  expect(requests()).toEqual([
    {
      params: { path: { id: 'inc-1' } },
      body: {
        answers: [
          { answer: '7', entryId: 'o1', value: 'C' },
          { answer: '14', entryId: 'o1', value: null },
        ],
      },
    },
  ]);
  expect(moved).toHaveBeenCalledWith('v2', 'v3');
  expect(invalidated).toHaveBeenCalledWith({ queryKey: incidentKeys.detail('inc-1') });
  expect(screen.getByTestId('property')).toHaveTextContent(
    'Updated after your change: attempted is now completed; the property answer "None" is taken off.',
  );
  for (const elsewhere of ['report', 'nibrs']) expect(screen.getByTestId(elsewhere)).toBeEmptyDOMElement();
  await userEvent.click(screen.getByRole('button', { name: /Dismiss/ }));
  expect(screen.getByTestId('property')).toBeEmptyDOMElement();
});

it('follows the kind of the place the report was moved to, and empties it only where it came from the old place', async () => {
  const { client, incident } = mount();
  const movedTo = (locationId: string) =>
    client.setQueryData(incidentKeys.detail('inc-1'), { ...incident, locationId } as Incident);

  // The report as the save left it, not as the screen last drew it.
  movedTo('road');
  await follow('report', 'elm');
  expect(sent()[0]).toEqual([{ answer: '9', entryId: 'o1', value: '13' }]);

  movedTo('field');
  await follow('report', 'elm');
  expect(sent()[1]).toEqual([{ answer: '9', entryId: 'o1', value: null }]);

  // From a place of another kind, the answer was the officer's "Kind of place".
  await follow('report', 'road');
  expect(sent()).toHaveLength(2);
});

it('sends nothing where every answer still says what the report does, and says nothing', async () => {
  mount();
  expect(await follow('nibrs')).toBe(true);
  expect(readNibrs).toHaveBeenCalledTimes(1);
  expect(post).not.toHaveBeenCalled();
  expect(moved).not.toHaveBeenCalled();
  expect(screen.getByTestId('nibrs')).toBeEmptyDOMElement();
});

it.each([
  ['past Draft', { status: 'Open' }],
  ['without the right to change the report', { permissions: ['property.write', 'location.read'] }],
])('neither reads nor sends %s, and holds nothing back', async (_, options) => {
  mount(options);
  view = attempt({ property: laptopTaken });
  expect(await follow('property')).toBe(true);
  expect(readNibrs).not.toHaveBeenCalled();
  expect(post).not.toHaveBeenCalled();
});

it('reads no place for somebody who may not read places, and follows the rest', async () => {
  mount({ permissions: ['incident.write'] });
  view = attempt({ property: laptopTaken });
  await follow('report', 'road');
  expect(sent()[0]).toHaveLength(2);
  expect(readPlace).not.toHaveBeenCalled();
});

it('reads no place where no answer rests on it', async () => {
  mount();
  view = attempt({ filledAnswers: { answers: [{ answer: '7', entryId: 'o1', kind: 'FromEntries' }] } });
  await follow('report', 'road');
  expect(readNibrs).toHaveBeenCalledTimes(1);
  expect(readPlace).not.toHaveBeenCalled();
});

it('takes a filled-in injury off with the last offense that asks it, by what the lists say of each offense', async () => {
  mount();
  view = attempt({
    victims: [
      { id: 'v1', sequenceLabel: '001', details: { offenseCodes: ['13C'], injuries: ['M'] } },
    ] as unknown as IncidentNibrs['victims'],
    filledAnswers: {
      answers: [{ answer: '33', entryId: 'v1', kind: 'FromEntries' }],
    } as IncidentNibrs['filledAnswers'],
  });
  readLists.mockReturnValue({ offenses: [{ code: '13C', usesInjury: false }] });
  post.mockResolvedValueOnce({
    ...nowCompleted,
    answers: [{ answer: '33', entryId: 'v1', outcome: 'Followed', value: null }],
  });
  expect(await follow('nibrs')).toBe(true);
  expect(sent()).toEqual([[{ answer: '33', entryId: 'v1', value: null }]]);
  expect(screen.getByTestId('nibrs')).toHaveTextContent('the injury of victim 001 is no longer answered');
});

it('says that the save stands when a follow is refused, and tries again from the report as it is then', async () => {
  mount();
  view = attempt({ property: laptopTaken });
  post.mockRejectedValueOnce(new ApiProblem(409, { title: 'Locked', status: 409, detail: 'Sgt. Cole is editing it.' }));

  expect(await follow('property')).toBe(false);

  expect(moved).not.toHaveBeenCalled();
  expect(screen.getByRole('alert')).toHaveTextContent(
    'Saved, but the answers filled in for the state report were not brought in step',
  );
  expect(screen.getByRole('alert')).toHaveTextContent('Sgt. Cole is editing it.');

  await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
  await waitFor(() => expect(screen.getByTestId('property')).toHaveTextContent('attempted is now completed'));
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  expect(post).toHaveBeenCalledTimes(2);
});

it('shows the report as it is now where the answer of a follow was lost, since it may have gone through', async () => {
  const { invalidated } = mount();
  view = attempt({ property: laptopTaken });
  post.mockImplementationOnce(() => {
    // The server had changed the report before the connection dropped.
    view = attempt({ property: laptopTaken }, 'C', null);
    return Promise.reject(new TypeError('Failed to fetch'));
  });
  expect(await follow('property')).toBe(false);
  expect(invalidated).toHaveBeenCalledWith({ queryKey: incidentKeys.detail('inc-1') });
  // Nothing is left to send, and the notice goes.
  await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
  await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());
  expect(post).toHaveBeenCalledTimes(1);
});

it('sends nothing before it can say what followed: the words are read first', async () => {
  mount();
  view = attempt({ property: laptopTaken });
  readLists.mockRejectedValueOnce(new Error('down'));
  expect(await follow('property')).toBe(false);
  expect(post).not.toHaveBeenCalled();
});

it('tries again with the place the report had before the save', async () => {
  const { client, incident } = mount();
  client.setQueryData(incidentKeys.detail('inc-1'), { ...incident, locationId: 'field' } as Incident);
  post.mockRejectedValueOnce(new Error('down'));
  expect(await follow('report', 'elm')).toBe(false);
  await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
  await waitFor(() => expect(post).toHaveBeenCalledTimes(2));
  expect(sent()[1]).toEqual(sent()[0]);
});

it('makes a failed follow good with the next save, whatever it was of: the place the report left is not forgotten', async () => {
  const { client, incident } = mount();
  const movedTo = (locationId: string | null) =>
    client.setQueryData(incidentKeys.detail('inc-1'), { ...incident, locationId } as Incident);
  movedTo('field');
  post.mockRejectedValueOnce(new Error('down'));
  expect(await follow('report', 'elm')).toBe(false);

  // An item added, with the warning left standing: the kind of the old place goes now.
  expect(await follow('property')).toBe(true);
  expect(sent()[1]).toEqual([{ answer: '9', entryId: 'o1', value: null }]);

  // Gone through: the place is no longer one the answers are behind on.
  expect(await follow('property')).toBe(true);
  expect(post).toHaveBeenCalledTimes(2);
});

it('makes it good after a second move too, from the place the answer came from', async () => {
  const { client, incident } = mount();
  const movedTo = (locationId: string) =>
    client.setQueryData(incidentKeys.detail('inc-1'), { ...incident, locationId } as Incident);
  kinds.lot = null;
  movedTo('field');
  post.mockRejectedValueOnce(new Error('down'));
  await follow('report', 'elm');
  movedTo('lot');
  await follow('report', 'field');
  expect(sent()[1]).toEqual([{ answer: '9', entryId: 'o1', value: null }]);
});

it('takes a place that is no longer in the index for one of no kind, and holds nothing back for it', async () => {
  const { client, incident } = mount();
  client.setQueryData(incidentKeys.detail('inc-1'), { ...incident, locationId: 'field' } as Incident);
  expect(await follow('report', 'gone')).toBe(true);
  client.setQueryData(incidentKeys.detail('inc-1'), { ...incident, locationId: 'gone' } as Incident);
  expect(await follow('nibrs')).toBe(true);
  expect(post).not.toHaveBeenCalled();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
});

it('holds a save and a submit from the save on, while the reads it waits for are still out', async () => {
  mount();
  let answered: () => void = () => undefined;
  const read = new Promise<void>((resolve) => (answered = resolve));
  let settled = false;
  let done: Promise<unknown> = Promise.resolve();
  await act(async () => {
    done = hook.follow('property', undefined, read);
    void hook.settled().then(() => (settled = true));
    await new Promise((resolve) => setTimeout(resolve));
  });
  expect(readNibrs).not.toHaveBeenCalled();
  expect(settled).toBe(false);
  view = attempt({ property: laptopTaken });
  await act(async () => {
    answered();
    await done;
  });
  expect(sent()).toHaveLength(1);
  expect(settled).toBe(true);
});

it('follows a save whose reads failed: it reads what it needs itself', async () => {
  mount();
  view = attempt({ property: laptopTaken });
  expect(await follow('property', undefined, Promise.reject(new Error('down')))).toBe(true);
  expect(sent()).toHaveLength(1);
});

it('sends one at a time: a second save’s follow reads the report as the first left it, and a save can wait for both', async () => {
  mount();
  view = attempt({ property: laptopTaken });
  let answer: (value: unknown) => void = () => undefined;
  post.mockImplementationOnce(() => new Promise((resolve) => (answer = resolve)));
  const order: string[] = [];
  let both: Promise<unknown> = Promise.resolve();
  await act(async () => {
    const first = hook.follow('property').then(() => order.push('first'));
    const second = hook.follow('nibrs').then(() => order.push('second'));
    both = Promise.all([first, second]);
    void hook.settled().then(() => order.push('settled'));
    await vi.waitFor(() => expect(post).toHaveBeenCalledTimes(1));
  });
  expect(readNibrs).toHaveBeenCalledTimes(1);
  await act(async () => {
    // As the first left it: completed, with no property answer and neither to follow again.
    view = attempt({ property: laptopTaken }, 'C', null);
    answer(nowCompleted);
    await both;
  });
  expect(order).toEqual(['first', 'second', 'settled']);
  expect(readNibrs).toHaveBeenCalledTimes(2);
  expect(post).toHaveBeenCalledTimes(1);
});
