// The new-name form mounted with the agency settings as fixtures: the router, the session and the API are replaced,
// so this checks what the screen sends and shows from what the server answers.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'Alt+M', save: 'Alt+S', release: 'Alt+R' },
};
const allPermissions = ['name.read', 'name.write', 'records.read'];
const user = { userId: 'me', permissions: allPermissions };
const blocker: { shouldBlock: () => boolean } = { shouldBlock: () => false };

const createName = vi.fn();
const findMatches = vi.fn();
const navigate = vi.fn();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/names">{children}</a>,
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: () => boolean }) => {
    blocker.shouldBlock = shouldBlockFn;
    return { status: 'idle' };
  },
  useNavigate: () => navigate,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
  createName: (...args: unknown[]) => createName(...args) as unknown,
  findMatches: (...args: unknown[]) => findMatches(...args) as unknown,
}));

const { NameCreateScreen } = await import('./NameCreateScreen');

const candidate = {
  nameId: '22222222-2222-4222-8222-222222222222',
  recordNumber: 10001,
  nameType: 'Person',
  lastOrBusinessName: 'Carter',
  firstName: 'Marcus',
  dateOfBirth: '1994-03-12T00:00:00',
  score: 60,
  strength: 3,
  hasConflicts: false,
  evidence: [],
};

function show(seed = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NameCreateScreen seed={seed} />
    </QueryClientProvider>,
  );
}

const lastName = () => screen.getByRole('textbox', { name: /Last name/ });

beforeEach(() => {
  createName.mockReset();
  findMatches.mockReset();
  findMatches.mockResolvedValue([]);
  navigate.mockReset();
  user.permissions = allPermissions;
});

describe('the new-name form', () => {
  it('starts from what was searched for, and passes axe', async () => {
    const { container } = show({ last: 'Carter', dob: '1994-03-12' });
    expect(lastName()).toHaveValue('Carter');
    expect(screen.getByLabelText(/Date of birth/)).toHaveValue('1994-03-12');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says so to a user who may search names but not add them', () => {
    user.permissions = ['name.read'];
    show();
    expect(screen.getByText('You can search names but not add them.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Create name/ })).toBeNull();
  });

  it('shows the possible matches while typing, after the name has two letters', async () => {
    findMatches.mockResolvedValue([candidate]);
    const u = userEvent.setup();
    show();
    await u.type(lastName(), 'C');
    expect(screen.getByText('Type at least two letters of the name to check the index.')).toBeInTheDocument();
    await u.type(lastName(), 'arter');
    expect(await screen.findByText('1 possible match, best first.')).toBeInTheDocument();
    expect(findMatches).toHaveBeenCalled();
    expect(findMatches.mock.calls.at(-1)?.[0]).toMatchObject({ lastOrBusinessName: 'Carter' });
    await u.click(screen.getByRole('button', { name: 'Use this record' }));
    expect(navigate).toHaveBeenCalledWith({ to: '/names/$nameId', params: { nameId: candidate.nameId } });
  });

  it('creates the name and opens it with the notice, and the leave guard lets it go', async () => {
    let blocksLeaving: boolean | undefined;
    navigate.mockImplementation(() => {
      blocksLeaving = blocker.shouldBlock();
      return Promise.resolve();
    });
    createName.mockResolvedValue({
      recordNumber: 10050,
      linkedToExisting: false,
      detailsProposed: [],
      name: { id: '33333333-3333-4333-8333-333333333333' },
    });
    const u = userEvent.setup();
    show();
    await u.type(lastName(), 'nguyen');
    expect(blocker.shouldBlock()).toBe(true);
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    // Name case on leaving the field, as the Blazor page.
    expect(createName.mock.calls[0]?.[0]).toMatchObject({ lastOrBusinessName: 'Nguyen', nameType: 'Person' });
    expect(navigate.mock.calls[0]?.[0]).toMatchObject({
      to: '/names/$nameId',
      params: { nameId: '33333333-3333-4333-8333-333333333333' },
      state: { nameNotice: { kind: 'created' } },
    });
    expect(blocksLeaving).toBe(false);
  });

  it('shows the duplicate review, and sends the review with Create new record anyway', async () => {
    createName
      .mockRejectedValueOnce(
        new ApiProblem(409, { code: 'name.possible-duplicate', matches: [{ candidate, action: 1 }] } as never),
      )
      .mockResolvedValueOnce({ recordNumber: 10051, linkedToExisting: false, detailsProposed: [], name: { id: 'x' } });
    const u = userEvent.setup();
    show({ last: 'Carter' });
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    expect(await screen.findByRole('heading', { name: 'Possible duplicate: check before creating' })).toHaveFocus();
    await u.click(screen.getByText(/I have checked these records/));
    await u.click(screen.getByRole('button', { name: 'Create new record anyway' }));
    await waitFor(() => expect(createName).toHaveBeenCalledTimes(2));
    expect(createName.mock.calls[1]?.[0]).toMatchObject({ reviewedMatchNameIds: [candidate.nameId] });
  });

  it('for a role that may create but not read names: says which number was made and clears the form', async () => {
    createName.mockResolvedValue({ recordNumber: 10052, linkedToExisting: false, detailsProposed: [], name: null });
    const u = userEvent.setup();
    show({ last: 'Carter' });
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    expect(await screen.findByText('Name No. 10052 created.')).toBeInTheDocument();
    expect(lastName()).toHaveValue('');
    expect(navigate).not.toHaveBeenCalled();
  });

  it('for that role, says so when automatic linking used an existing record instead', async () => {
    createName.mockResolvedValue({ recordNumber: 10000, linkedToExisting: true, detailsProposed: [], name: null });
    const u = userEvent.setup();
    show({ last: 'Carter' });
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    expect(
      await screen.findByText('Name No. 10000 was already in the index and was used instead of a new one.'),
    ).toBeInTheDocument();
  });

  it('shows the possible matches only for what is typed now', async () => {
    findMatches.mockResolvedValueOnce([candidate]).mockReturnValue(new Promise(() => {}));
    const u = userEvent.setup();
    show();
    await u.type(lastName(), 'Carter');
    expect(await screen.findByRole('button', { name: 'Use this record' })).toBeInTheDocument();
    await u.type(lastName(), 's');
    expect(screen.queryByRole('button', { name: 'Use this record' })).toBeNull();
  });

  it('puts a server validation error on its field', async () => {
    createName.mockRejectedValueOnce(
      new ApiProblem(400, { code: 'validation', errors: { FirstName: ['First name is too long.'] } } as never),
    );
    const u = userEvent.setup();
    show({ last: 'Carter' });
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    expect(await screen.findByRole('textbox', { name: /First name/ })).toHaveAccessibleDescription(
      /First name is too long\./,
    );
  });

  it('Create anyway with a form that is no longer valid shows the error summary', async () => {
    createName.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'name.possible-duplicate', matches: [{ candidate, action: 1 }] } as never),
    );
    const u = userEvent.setup();
    show({ last: 'Carter' });
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await screen.findByRole('heading', { name: /Possible duplicate/ });
    await u.click(screen.getByText(/I have checked these records/));
    // The weight is not one of the values the review was for, so the review stays.
    await u.type(screen.getByRole('textbox', { name: /Weight/ }), '5000');
    await u.click(screen.getByRole('button', { name: 'Create new record anyway' }));
    expect(await screen.findByRole('link', { name: /Weight/ })).toBeInTheDocument();
    expect(createName).toHaveBeenCalledTimes(1);
  });

  it('drops the review once the values it was for change', async () => {
    createName.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'name.possible-duplicate', matches: [{ candidate, action: 1 }] } as never),
    );
    const u = userEvent.setup();
    show({ last: 'Carter' });
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await screen.findByRole('heading', { name: /Possible duplicate/ });
    await u.type(screen.getByRole('textbox', { name: /First name/ }), 'Dana');
    expect(screen.queryByRole('heading', { name: /Possible duplicate/ })).toBeNull();
  });

  it('offers no "Open this record" to a role that cannot read names, and focuses its created message', async () => {
    user.permissions = ['name.write'];
    createName
      .mockRejectedValueOnce(
        new ApiProblem(409, { code: 'name.possible-duplicate', matches: [{ candidate, action: 1 }] } as never),
      )
      .mockResolvedValueOnce({ recordNumber: 10053, linkedToExisting: false, detailsProposed: [], name: null });
    const u = userEvent.setup();
    show({ last: 'Carter' });
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await screen.findByRole('heading', { name: /Possible duplicate/ });
    expect(screen.queryByRole('button', { name: 'Open this record' })).toBeNull();
    await u.click(screen.getByText(/I have checked these records/));
    await u.click(screen.getByRole('button', { name: 'Create new record anyway' }));
    const message = await screen.findByText('Name No. 10053 created.');
    await waitFor(() => expect(message.closest('[tabindex="-1"]')).toHaveFocus());
  });
});
