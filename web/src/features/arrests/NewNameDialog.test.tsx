// The new-name dialog with the Names API replaced: search before create, and what is sent.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';

let matchAnswer: unknown[] = [];
/** When set, the search waits for it. */
let matchPending: Promise<void> | undefined;
let createAnswer: unknown;
/** When set, the create waits for it. */
let createPending: Promise<unknown> | undefined;
const matched: unknown[] = [];
const createdBodies: unknown[] = [];

vi.mock('../../api/names', async (original) => ({
  ...(await original<typeof import('../../api/names')>()),
  findMatches: (body: unknown) => {
    matched.push(body);
    return matchPending ? matchPending.then(() => matchAnswer) : Promise.resolve(matchAnswer);
  },
  createName: (body: unknown) => {
    createdBodies.push(body);
    if (createPending) return createPending;
    return createAnswer instanceof Error ? Promise.reject(createAnswer) : Promise.resolve(createAnswer);
  },
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () => Promise.resolve(type === 'Sex' ? [{ id: 'sex-m', label: 'Male' }] : []),
  }),
}));

const { NewNameDialog, namePartsFromTyped, settleMs } = await import('./NewNameDialog');

/** Presses a button of a list or panel that has just appeared, once it takes presses. */
async function pressOnceReady(name: string) {
  const button = await screen.findByRole('button', { name });
  await waitFor(() => expect(button).toBeEnabled(), { timeout: settleMs * 3 });
  await userEvent.click(button);
}

const onChosen = vi.fn();
const onCancel = vi.fn();
function mount(typed = 'Doe, Jane') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NewNameDialog typed={typed} onCancel={onCancel} onChosen={onChosen} />
    </QueryClientProvider>,
  );
}

const doe = {
  nameId: 'n-doe',
  recordNumber: 10002,
  nameType: 'Person',
  lastOrBusinessName: 'Doe',
  firstName: 'Jane',
  middleName: null,
  dateOfBirth: '1990-01-02',
  score: 80,
  strength: 3,
  hasConflicts: false,
  evidence: [],
};

describe('a new name from the new-arrest form', () => {
  beforeEach(() => {
    matchAnswer = [];
    matched.length = 0;
    createdBodies.length = 0;
    onChosen.mockClear();
    onCancel.mockClear();
    createPending = undefined;
    matchPending = undefined;
    createAnswer = {
      recordNumber: 10100,
      linkedToExisting: false,
      detailsProposed: false,
      name: { id: 'n-new', lastOrBusinessName: 'Doe', firstName: 'Jane' },
    };
  });

  it('starts from what was typed, searches first, and offers a match to choose instead', async () => {
    matchAnswer = [doe];
    mount();
    expect(screen.getByRole('textbox', { name: /^Last name/ })).toHaveValue('Doe');
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveValue('Jane');
    await userEvent.click(screen.getByRole('button', { name: 'Find or create the name' }));
    expect(await screen.findByText('These people are already in the name index')).toBeInTheDocument();
    expect(matched[0]).toMatchObject({ nameType: 'Person', lastOrBusinessName: 'Doe', firstName: 'Jane' });
    expect(createdBodies).toHaveLength(0);
    await pressOnceReady('Choose Doe, Jane');
    expect(onChosen).toHaveBeenCalledWith({ id: 'n-doe', label: 'Doe, Jane', dateOfBirth: '1990-01-02' });
  });

  it('creates the name when none match, or when the user passes over the matches, and chooses it', async () => {
    const { container } = mount();
    await userEvent.click(screen.getByRole('button', { name: 'Find or create the name' }));
    await waitFor(() => expect(onChosen).toHaveBeenCalledWith({ id: 'n-new', label: 'Doe, Jane' }));
    expect(createdBodies[0]).toMatchObject({ nameType: 'Person', lastOrBusinessName: 'Doe', reviewedMatchNameIds: [] });
    expect((await axe(container)).violations).toEqual([]);
  });

  it('sends the passed-over matches as reviewed, and shows the server duplicate check when it still stops', async () => {
    matchAnswer = [doe];
    createAnswer = new ApiProblem(409, {
      status: 409,
      code: 'name.possible-duplicate',
      title: 'Possible duplicate',
      detail: 'This may be a person already in the index.',
      matches: [{ candidate: doe, action: 1 }],
    } as never);
    mount();
    await userEvent.click(screen.getByRole('button', { name: 'Find or create the name' }));
    await pressOnceReady('None of these: create the name');
    await waitFor(() => expect(createdBodies).toHaveLength(1));
    expect(createdBodies[0]).toMatchObject({ reviewedMatchNameIds: ['n-doe'] });
    // The Names screens' review panel: nothing was created; the user decides.
    expect(await screen.findByRole('heading', { name: /may already be|duplicate|already/i })).toBeInTheDocument();
    expect(onChosen).not.toHaveBeenCalled();
  });

  it("holds the review panel's buttons for a moment too, so a double click on the create opens nobody", async () => {
    matchAnswer = [];
    createAnswer = new ApiProblem(409, {
      status: 409,
      code: 'name.possible-duplicate',
      title: 'Possible duplicate',
      detail: 'This may be a person already in the index.',
      matches: [{ candidate: doe, action: 1 }],
    } as never);
    mount();
    await userEvent.dblClick(screen.getByRole('button', { name: 'Find or create the name' }));
    const open = await screen.findByRole('button', { name: 'Open this record' });
    expect(open).toBeDisabled();
    await userEvent.click(open);
    expect(onChosen).not.toHaveBeenCalled();
    await pressOnceReady('Open this record');
    expect(onChosen).toHaveBeenCalledWith({ id: 'n-doe', label: 'Doe, Jane', dateOfBirth: '1990-01-02' });
  });

  it('asks for the last name before searching', async () => {
    mount('');
    await userEvent.click(screen.getByRole('button', { name: 'Find or create the name' }));
    expect(await screen.findByText('Enter the last name.')).toBeInTheDocument();
    expect(matched).toHaveLength(0);
  });

  it('takes the typed name as last, first and middle, whichever way it was typed', () => {
    expect(namePartsFromTyped('Doe, Jane Q')).toEqual({ last: 'Doe', first: 'Jane', middle: 'Q' });
    expect(namePartsFromTyped('Pat Smith')).toEqual({ last: 'Smith', first: 'Pat', middle: '' });
    expect(namePartsFromTyped('Jane  Quinn   Doe')).toEqual({ last: 'Doe', first: 'Jane', middle: 'Quinn' });
    expect(namePartsFromTyped('Doe')).toEqual({ last: 'Doe', first: '', middle: '' });
    expect(namePartsFromTyped('')).toEqual({ last: '', first: '', middle: '' });
  });

  it('searches again after the name is changed, rather than create against matches for the old one', async () => {
    matchAnswer = [doe];
    mount();
    await userEvent.click(screen.getByRole('button', { name: 'Find or create the name' }));
    expect(await screen.findByText('These people are already in the name index')).toBeInTheDocument();
    const last = screen.getByRole('textbox', { name: /^Last name/ });
    await userEvent.clear(last);
    await userEvent.type(last, 'Dow');
    expect(screen.queryByText('These people are already in the name index')).toBeNull();
    matchAnswer = [];
    await userEvent.click(screen.getByRole('button', { name: 'Find or create the name' }));
    await waitFor(() => expect(createdBodies).toHaveLength(1));
    expect(matched).toHaveLength(2);
    expect(matched[1]).toMatchObject({ lastOrBusinessName: 'Dow' });
    expect(createdBodies[0]).toMatchObject({ lastOrBusinessName: 'Dow', reviewedMatchNameIds: [] });
  });

  it('cannot be cancelled or a match chosen while the create is out, so its answer never lands after a choice', async () => {
    matchAnswer = [doe];
    let answer: (v: unknown) => void = () => undefined;
    createAnswer = undefined;
    mount();
    await userEvent.click(screen.getByRole('button', { name: 'Find or create the name' }));
    await screen.findByText('These people are already in the name index');
    createPending = new Promise((r) => {
      answer = r;
    });
    await pressOnceReady('None of these: create the name');
    await waitFor(() => expect(createdBodies).toHaveLength(1));
    expect(screen.getByRole('button', { name: 'Cancel' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Choose Doe, Jane' })).toBeDisabled();
    answer({ recordNumber: 10100, name: { id: 'n-new', lastOrBusinessName: 'Doe', firstName: 'Jane' } });
    await waitFor(() => expect(onChosen).toHaveBeenCalledTimes(1));
    expect(onChosen).toHaveBeenCalledWith({ id: 'n-new', label: 'Doe, Jane' });
    expect(onCancel).not.toHaveBeenCalled();
  });

  it('keeps the focus on the button and the fields read only while the search is out', async () => {
    matchAnswer = [doe];
    let answer: () => void = () => undefined;
    matchPending = new Promise<void>((r) => {
      answer = r;
    });
    mount();
    const find = screen.getByRole('button', { name: 'Find or create the name' });
    await userEvent.click(find);
    await waitFor(() => expect(matched).toHaveLength(1));
    expect(find).toHaveFocus();
    expect(screen.getByRole('textbox', { name: /^Last name/ })).toHaveAttribute('readonly');
    // A second press meanwhile sends nothing.
    await userEvent.click(find);
    expect(matched).toHaveLength(1);
    answer();
    expect(await screen.findByText('These people are already in the name index')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Last name/ })).not.toHaveAttribute('readonly');
    expect(createdBodies).toHaveLength(0);
  });

  it('moves the focus to the matches, so a second press never creates past them unseen', async () => {
    matchAnswer = [doe];
    mount();
    const find = screen.getByRole('button', { name: 'Find or create the name' });
    // No frame ever runs: the focus must move in the render that puts the list on screen, not a frame later.
    const frame = vi.spyOn(window, 'requestAnimationFrame').mockImplementation(() => 0);
    try {
      find.focus();
      await userEvent.keyboard('{Enter}');
      expect(await screen.findByRole('group', { name: 'These people are already in the name index' })).toHaveFocus();
      // The repeat lands on the list, not on "None of these".
      await userEvent.keyboard('{Enter}');
      expect(createdBodies).toHaveLength(0);
    } finally {
      frame.mockRestore();
    }
  });

  it('holds the new buttons for a moment, so the second click of a double click chooses nobody', async () => {
    matchAnswer = [doe];
    mount();
    const find = screen.getByRole('button', { name: 'Find or create the name' });
    await userEvent.dblClick(find);
    expect(await screen.findByRole('button', { name: 'Choose Doe, Jane' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'None of these: create the name' })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Choose Doe, Jane' }));
    expect(onChosen).not.toHaveBeenCalled();
    expect(createdBodies).toHaveLength(0);
    // Then they take presses as usual.
    await pressOnceReady('Choose Doe, Jane');
    expect(onChosen).toHaveBeenCalledWith({ id: 'n-doe', label: 'Doe, Jane', dateOfBirth: '1990-01-02' });
  });
});
