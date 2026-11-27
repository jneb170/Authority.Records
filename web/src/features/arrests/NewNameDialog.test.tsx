// The new-name dialog with the Names API replaced: search before create, and what is sent.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';

let matchAnswer: unknown[] = [];
let createAnswer: unknown;
const matched: unknown[] = [];
const createdBodies: unknown[] = [];

vi.mock('../../api/names', async (original) => ({
  ...(await original<typeof import('../../api/names')>()),
  findMatches: (body: unknown) => {
    matched.push(body);
    return Promise.resolve(matchAnswer);
  },
  createName: (body: unknown) => {
    createdBodies.push(body);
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

const { NewNameDialog } = await import('./NewNameDialog');

const onChosen = vi.fn();
function mount(typed = 'Doe, Jane') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NewNameDialog typed={typed} onCancel={vi.fn()} onChosen={onChosen} />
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
    await userEvent.click(screen.getByRole('button', { name: 'Choose Doe, Jane' }));
    expect(onChosen).toHaveBeenCalledWith({ id: 'n-doe', label: 'Doe, Jane' });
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
    await userEvent.click(await screen.findByRole('button', { name: 'None of these: create the name' }));
    await waitFor(() => expect(createdBodies).toHaveLength(1));
    expect(createdBodies[0]).toMatchObject({ reviewedMatchNameIds: ['n-doe'] });
    // The Names screens' review panel: nothing was created; the user decides.
    expect(await screen.findByRole('heading', { name: /may already be|duplicate|already/i })).toBeInTheDocument();
    expect(onChosen).not.toHaveBeenCalled();
  });

  it('asks for the last name before searching', async () => {
    mount('');
    await userEvent.click(screen.getByRole('button', { name: 'Find or create the name' }));
    expect(await screen.findByText('Enter the last name.')).toBeInTheDocument();
    expect(matched).toHaveLength(0);
  });
});
