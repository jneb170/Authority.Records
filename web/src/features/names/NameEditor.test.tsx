// The name editor on the profile, with the record lock replaced by one the test drives: Modify, Save, a lapse, a
// Modify again that fails, Enter while read only, and the possible-duplicate round trip. The router, the session and
// the API are replaced as in NameScreen.test.tsx.
import type { ReactNode } from 'react';
import { focusManager, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { todayIn } from './nameDisplay';
import { ApiProblem } from '../../api/problems';
import type { LockTakenOver } from '../../api/problems';
import type { LockMode } from '../../locks/useRecordLock';
import type { Name } from './api';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'Alt+M', save: 'Alt+S', release: 'Alt+R' },
};
const allPermissions = ['name.read', 'name.write', 'name.delete', 'records.read'];
const user = { userId: 'me', permissions: allPermissions };
// The leave guard the screen asked for, last render.
const blocker: { shouldBlock: () => boolean } = { shouldBlock: () => false };
let record: Name;

const saveName = vi.fn();
const saveOrganizationDetails = vi.fn();
// Each read of the record through its query.
const readsOfRecord = vi.fn(() => Promise.resolve(record));
// "Show the newest version" reads the record outside the cache; by default as the test's record now is.
const readName = vi.fn();
const recordDescriptors = vi.fn();
const deleteName = vi.fn();
const navigate = vi.fn();
const lock = {
  setMode: (() => {}) as (mode: LockMode) => void,
  // The lock taken over by another user: the hook ends in 'lost' with who, when and why.
  setTakenOver: (() => {}) as (t: LockTakenOver | undefined) => void,
  // What Modify does: take the lock, or find someone else took it.
  startResult: 'editing' as LockMode,
  stopEditing: vi.fn(),
};

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/names">{children}</a>,
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: () => boolean }) => {
    blocker.shouldBlock = shouldBlockFn;
    return { status: 'idle' };
  },
  useNavigate: () => navigate,
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
// The files card is the shared section's, tested on its own (components/AttachmentsSection.test.tsx).
vi.mock('../../components/AttachmentsSection', () => ({
  AttachmentsSection: ({ owner }: { owner: { route: string; id: string; isEditing: boolean } }) => (
    <p>
      Files of {owner.route} {owner.id}, {owner.isEditing ? 'changeable' : 'read only'}
    </p>
  ),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../../locks/useRecordLock', async () => {
  const { useState } = await import('react');
  return {
    useRecordLock: () => {
      const [mode, setMode] = useState<LockMode>('view');
      const [takenOver, setTakenOver] = useState<LockTakenOver>();
      lock.setMode = setMode;
      lock.setTakenOver = setTakenOver;
      return {
        mode,
        takenOver,
        takeOver: () => Promise.resolve('acquired'),
        waitForNewestRead: () => Promise.resolve(),
        secondsLeft: 600,
        expiring: false,
        problem: undefined,
        startEditing: () => {
          setMode(lock.startResult);
          return Promise.resolve(lock.startResult === 'editing');
        },
        stopEditing: () => {
          lock.stopEditing();
          setTakenOver(undefined);
          setMode('view');
          return Promise.resolve();
        },
        noteActivity: () => {},
        keepEditing: () => Promise.resolve(),
        markReleased: () => {
          setTakenOver(undefined);
          setMode('view');
        },
      };
    },
  };
});
// The name index detail (profile/NameIndexDetail.tsx) has its own tests: here it reads an empty profile.
vi.mock('./profile/profileApi', async (original) => ({
  ...(await original<typeof import('./profile/profileApi')>()),
  nameProfileQuery: (id: string) => ({
    queryKey: ['names', 'profile', id],
    queryFn: () =>
      Promise.resolve({
        nameId: id,
        aliases: [],
        additionalDatesOfBirth: [],
        identifiers: [],
        scarsMarksTattoos: [],
        addresses: [],
        emails: [],
        employers: [],
        descriptorHistory: [],
        organizations: [],
      }),
  }),
  recordDescriptors: (...args: unknown[]) => recordDescriptors(...args) as unknown,
}));
// An organization's people (organizations/OrganizationPeople.tsx) have their own tests: here none are recorded.
vi.mock('./organizations/peopleApi', async (original) => ({
  ...(await original<typeof import('./organizations/peopleApi')>()),
  organizationPeopleQuery: (id: string, page: number, pageSize: number) => ({
    queryKey: ['names', 'people', id, page, pageSize],
    queryFn: () => Promise.resolve({ items: [], totalCount: 0, pageNumber: 1, pageSize, totalPages: 0 }),
  }),
}));
// The proposed updates (proposals/ProposedUpdates.tsx): none waiting unless a test sets some.
let proposals: unknown[] = [];
const resolveProposal = vi.fn<(...args: unknown[]) => Promise<void>>(() => Promise.resolve());
vi.mock('./proposals/proposalsApi', async (original) => ({
  ...(await original<typeof import('./proposals/proposalsApi')>()),
  nameProposalsQuery: (id: string) => ({
    queryKey: ['names', 'proposed-updates', id],
    queryFn: () => Promise.resolve(proposals),
  }),
  resolveProposal: (...args: unknown[]) => resolveProposal(...args),
}));
// The address, as the pickers read it (components/LocationPicker.tsx) and, below, as the header does: one key for both, so
// a header left to ask the network gives the picker its failure when the picker opens before that has come back.
const readLocation = vi.hoisted(() => (id: string) => ({
  queryKey: ['locations', 'detail', id],
  queryFn: () => Promise.resolve({ id, recordNumber: 20000, streetLine: '100 Main St', city: 'Plano', zip: '75074' }),
}));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  locationQuery: readLocation,
}));
// The merge history (merges/, tested there): one merge that can be undone, so the edit's hold on it shows.
let merges: unknown[] = [];
vi.mock('./merges/mergesApi', async (original) => ({
  ...(await original<typeof import('./merges/mergesApi')>()),
  nameMergesQuery: (id: string) => ({ queryKey: ['names', 'merges', id], queryFn: () => Promise.resolve(merges) }),
  nameLinksQuery: (id: string) => ({ queryKey: ['names', 'links', id], queryFn: () => Promise.resolve([]) }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  nameQuery: (id: string) => ({ queryKey: ['names', 'detail', id], queryFn: () => readsOfRecord() as unknown }),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => Promise.resolve({}),
    enabled: ids.length > 0,
  }),
  nameMugshotsQuery: (id: string) => ({ queryKey: ['names', 'mugshots', id], queryFn: () => Promise.resolve([]) }),
  locationQuery: readLocation,
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  saveName: (...args: unknown[]) => saveName(...args) as unknown,
  saveOrganizationDetails: (...args: unknown[]) => saveOrganizationDetails(...args) as unknown,
  organizationTypesQuery: {
    queryKey: ['organization-types'],
    queryFn: () =>
      Promise.resolve([
        { code: 'Business', label: 'Business' },
        { code: 'FinancialInstitution', label: 'Financial institution' },
      ]),
  },
  readName: (...args: unknown[]) => readName(...args) as unknown,
  deleteName: (...args: unknown[]) => deleteName(...args) as unknown,
}));

const { NameScreen } = await import('./NameScreen');
const { markNameDeleted } = await import('./api');

const base = {
  id: '11111111-1111-4111-8111-111111111111',
  recordNumber: 10000,
  jurisdictionId: 'j',
  agencyId: 'a',
  nameType: 'Person',
  lastOrBusinessName: 'Carter',
  firstName: 'Marcus',
  dateOfBirth: '1994-03-12T00:00:00',
  socialSecurityNumber: '***-**-6789',
  isLocked: false,
  lockedByUserId: null,
  isRetired: false,
  createdBy: 'u',
  modifiedBy: null,
  createdAtUtc: '2026-01-01T12:00:00',
  updatedAtUtc: '2026-01-02T12:00:00',
} as unknown as Name;

const candidate = {
  nameId: '22222222-2222-4222-8222-222222222222',
  recordNumber: 10001,
  nameType: 'Person',
  lastOrBusinessName: 'Cartwright',
  firstName: 'Marcus',
  dateOfBirth: '1994-03-12T00:00:00',
  score: 60,
  strength: 3,
  hasConflicts: false,
  evidence: [],
};

let client: QueryClient;

async function show(shown: Name = base) {
  record = shown;
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <NameScreen id={base.id} />
    </QueryClientProvider>,
  );
  await screen.findByRole('heading', {
    level: 1,
    // The end of the heading: the record's number is before it.
    name: new RegExp(`${shown.nameType === 'Business' ? shown.lastOrBusinessName : 'Carter, Marcus'}$`),
  });
}

async function open(shown: Name = base) {
  await show(shown);
  const u = userEvent.setup();
  await u.click(screen.getByRole('button', { name: /^Modify/ }));
  return u;
}

const lastName = () => screen.getByRole('textbox', { name: /Last name/ });

beforeEach(() => {
  saveName.mockReset();
  saveOrganizationDetails.mockReset();
  readName.mockReset();
  readName.mockImplementation(() => Promise.resolve(record));
  recordDescriptors.mockReset();
  readsOfRecord.mockReset();
  readsOfRecord.mockImplementation(() => Promise.resolve(record));
  deleteName.mockReset();
  navigate.mockReset();
  lock.stopEditing.mockReset();
  lock.startResult = 'editing';
  user.permissions = allPermissions;
  proposals = [];
  merges = [];
  resolveProposal.mockReset();
  resolveProposal.mockImplementation(() => Promise.resolve());
});

describe('the name editor', () => {
  it('saves the change with the untouched fields as read, says so, and releases the lock', async () => {
    saveName.mockResolvedValue({ ...base, lastOrBusinessName: 'Cartwright' });
    const u = await open();
    await u.clear(lastName());
    await u.type(lastName(), 'cartwright');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    const [id, body] = saveName.mock.calls[0] as [string, Record<string, unknown>];
    expect(id).toBe(base.id);
    // Name case on leaving the field, as the Blazor page; the stored SSN's mask goes back as read.
    expect(body).toMatchObject({
      lastOrBusinessName: 'Cartwright',
      firstName: 'Marcus',
      socialSecurityNumber: '***-**-6789',
    });
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(lock.stopEditing).toHaveBeenCalled();

    // Modify again and Release with no change: the last session's "Saved." does not come back.
    await u.click(screen.getByRole('button', { name: /^Modify/ }));
    await u.click(screen.getByRole('button', { name: /^Release/ }));
    expect(screen.getByRole('button', { name: /^Modify/ })).toBeInTheDocument();
    expect(screen.queryByText('Saved.')).toBeNull();
  });

  it('keeps unsaved changes on screen, read only, through a lapse and a failed Modify again, and Enter sends nothing', async () => {
    const u = await open();
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    act(() => lock.setMode('lapsed'));
    expect(lastName()).toHaveValue('Cartwright');
    expect(lastName()).toHaveAttribute('readonly');
    await u.type(lastName(), '{Enter}');
    expect(saveName).not.toHaveBeenCalled();

    // Someone else took the lock: Modify again fails, and the changes still stay.
    lock.startResult = 'view';
    await u.click(screen.getByRole('button', { name: /Modify again/ }));
    expect(lastName()).toHaveValue('Cartwright');
    expect(screen.getByText('Your changes are not saved')).toBeInTheDocument();
    await u.type(lastName(), '{Enter}');
    expect(saveName).not.toHaveBeenCalled();

    // Until discarded.
    await u.click(screen.getByRole('button', { name: 'Discard changes' }));
    expect(screen.queryByRole('textbox', { name: /Last name/ })).toBeNull();
    expect(screen.queryByText('Your changes are not saved')).toBeNull();
  });

  it('shows the possible duplicates, and sends the review with Save anyway', async () => {
    saveName
      .mockRejectedValueOnce(
        new ApiProblem(409, { code: 'name.possible-duplicate', matches: [{ candidate, action: 1 }] } as never),
      )
      .mockResolvedValueOnce({ ...base, lastOrBusinessName: 'Cartwright' });
    const u = await open();
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    expect(await screen.findByRole('heading', { name: 'Possible duplicate: check before saving' })).toHaveFocus();

    await u.click(screen.getByText(/I have checked these records/));
    await u.click(screen.getByRole('button', { name: 'Save anyway' }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(2));
    const body = saveName.mock.calls[1]?.[1] as Record<string, unknown>;
    expect(body).toMatchObject({ lastOrBusinessName: 'Cartwright', reviewedMatchNameIds: [candidate.nameId] });
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: /Possible duplicate/ })).toBeNull();
  });

  it('drops an unsent review when the lock is released, and does not bring it back on Modify', async () => {
    saveName.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'name.possible-duplicate', matches: [{ candidate, action: 1 }] } as never),
    );
    const u = await open();
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await screen.findByRole('heading', { name: /Possible duplicate/ });
    await u.click(screen.getByRole('button', { name: /^Release/ }));
    await u.click(screen.getByRole('button', { name: /^Modify/ }));
    expect(screen.queryByRole('heading', { name: /Possible duplicate/ })).toBeNull();
  });

  it('deletes after confirming, and leaves for the list with the record number', async () => {
    // From the delete on, count the reads of the record; the leave sets off an invalidation in the same chain, while
    // the screen is still mounted (navigate is a mock), as an invalidation can in the app.
    deleteName.mockImplementation(() => {
      readsOfRecord.mockClear();
      return Promise.resolve(undefined);
    });
    navigate.mockImplementationOnce(() => client.invalidateQueries({ queryKey: ['names'] }));
    const u = await open();
    await u.click(screen.getByRole('button', { name: 'Delete name' }));
    await u.click(screen.getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(deleteName).toHaveBeenCalledWith(base.id);
    expect(navigate.mock.calls[0]?.[0]).toMatchObject({ to: '/names', state: { nameDeleted: 10000 } });
    // The deleted name is never read again (it answers 404): not by that invalidation, nor on focus.
    await act(async () => {
      focusManager.setFocused(false);
      focusManager.setFocused(true);
      await new Promise((r) => setTimeout(r, 50));
    });
    focusManager.setFocused(undefined);
    expect(readsOfRecord).not.toHaveBeenCalled();
  });

  it('moves focus to the SSN field on Replace, and back to Replace on Keep current', async () => {
    const u = await open();
    await u.click(screen.getByRole('button', { name: 'Replace' }));
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveFocus();
    await u.click(screen.getByRole('button', { name: 'Keep current' }));
    expect(screen.getByRole('button', { name: 'Replace' })).toHaveFocus();
  });

  it('asks before leaving with unsaved changes, and not once the name is deleted', async () => {
    deleteName.mockResolvedValue(undefined);
    // Asked as the router would, when the screen navigates away after the delete.
    let blocksLeaving: boolean | undefined;
    navigate.mockImplementation(() => {
      blocksLeaving = blocker.shouldBlock();
      return Promise.resolve();
    });
    const u = await open();
    expect(blocker.shouldBlock()).toBe(false);
    await u.type(lastName(), 'x');
    expect(blocker.shouldBlock()).toBe(true);
    await u.click(screen.getByRole('button', { name: 'Delete name' }));
    await u.click(screen.getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(blocksLeaving).toBe(false);
  });

  it('offers no Modify without name.write, and no Delete without name.delete', async () => {
    user.permissions = ['name.read', 'records.read'];
    await show();
    expect(screen.queryByRole('button', { name: /^Modify/ })).toBeNull();
    expect(screen.getByText('You can read this name but not change it.')).toBeInTheDocument();
  });

  it('offers no Delete while editing without name.delete', async () => {
    user.permissions = ['name.read', 'name.write', 'records.read'];
    await open();
    expect(lastName()).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Delete name' })).toBeNull();
  });

  it('asks before turning a person into an organization, and keeps the person if cancelled', async () => {
    const u = await open();
    const type = () => screen.getByRole('button', { name: /Name type/ });
    await u.click(type());
    await u.click(screen.getByRole('option', { name: 'Organization' }));
    expect(screen.getByRole('alertdialog', { name: 'Change this name to an organization?' })).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.getByRole('textbox', { name: /First name/ })).toBeInTheDocument();
    await u.click(type());
    await u.click(screen.getByRole('option', { name: 'Organization' }));
    await u.click(screen.getByRole('button', { name: 'Change to an organization' }));
    expect(screen.queryByRole('textbox', { name: /First name/ })).toBeNull();
    expect(screen.getByRole('textbox', { name: /Organization name/ })).toBeInTheDocument();
  });

  it('offers no change to a person for an organization with a type or a closed date (1.13, D2)', async () => {
    record = {
      ...base,
      nameType: 'Business',
      lastOrBusinessName: 'Quick Stop, LLC',
      firstName: null,
      organizationType: 'Business',
    } as Name;
    client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <NameScreen id={base.id} />
      </QueryClientProvider>,
    );
    await screen.findByRole('heading', { level: 1, name: /Quick Stop, LLC$/ });
    await userEvent.setup().click(screen.getByRole('button', { name: /^Modify/ }));
    expect(screen.getByRole('button', { name: /Name type/ })).toBeDisabled();
    expect(screen.getByText(/An organization with a type or a closed date cannot become a person/)).toBeInTheDocument();
  });

  it('shows an organization’s type and closed date, offering the change only while editing (1.13 PR 5a)', async () => {
    const org = { ...base, nameType: 'Business', lastOrBusinessName: 'Quick Stop, LLC', firstName: null } as Name;
    await show(org);
    const card = screen.getByRole('region', { name: 'Type and closed date' });
    expect(within(card).getByText('Still operating')).toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: /Change type or closed date/ })).not.toBeInTheDocument();
    await userEvent.setup().click(screen.getByRole('button', { name: /^Modify/ }));
    expect(within(card).getByRole('button', { name: /Change type or closed date/ })).toBeInTheDocument();
  });

  it('saves the details over the version the type’s save made, keeping what was typed (1.13 PR 5a)', async () => {
    const org = {
      ...base,
      version: 'v1',
      nameType: 'Business',
      lastOrBusinessName: 'Quick Stop',
      firstName: null,
    } as Name;
    saveOrganizationDetails.mockResolvedValue({ ...org, version: 'v2', organizationType: 'Business' });
    saveName.mockResolvedValue({ ...org, version: 'v3' });
    const u = await open(org);
    const name = screen.getByRole('textbox', { name: /Organization name/ });
    await u.type(name, 'x');
    // The server's record after the type's save, for the read that follows it.
    record = { ...org, version: 'v2', organizationType: 'Business' } as Name;
    await u.click(screen.getByRole('button', { name: /Change type or closed date/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Organization type and closed date' });
    await u.click(within(dialog).getByRole('button', { name: /Type/ }));
    await u.click(await screen.findByRole('option', { name: 'Business' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(saveOrganizationDetails).toHaveBeenCalledTimes(1));
    expect(saveOrganizationDetails.mock.calls[0]?.[1]).toMatchObject({
      organizationType: 'Business',
      expectedVersion: 'v1',
    });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(name).toHaveValue('Quick Stopx');

    await u.click(screen.getByRole('button', { name: /^Save/ }));
    // A rename of an organization asks first whether to keep the old name (1.13 PR 5b, D6).
    const ask = await screen.findByRole('dialog', { name: 'Keep the old name as a prior name?' });
    await u.click(within(ask).getByRole('button', { name: 'Save without keeping it' }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({
      expectedVersion: 'v2',
      lastOrBusinessName: 'Quick Stopx',
      keepPriorNameUntil: null,
    });
  });

  it('keeps an organization’s old name as a prior name when asked, and asks again only for another name (1.13 PR 5b)', async () => {
    const org = { ...base, nameType: 'Business', lastOrBusinessName: 'Quick Stop', firstName: null } as Name;
    saveName
      .mockRejectedValueOnce(
        new ApiProblem(400, { code: 'validation', errors: { PrimaryPhone: ['Enter a valid phone number.'] } } as never),
      )
      .mockResolvedValue({ ...org, version: 'v3', lastOrBusinessName: 'Quick Stop Two' });
    const u = await open(org);
    const name = screen.getByRole('textbox', { name: /Organization name/ });
    await u.type(name, ' Two');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    const ask = await screen.findByRole('dialog', { name: 'Keep the old name as a prior name?' });
    expect(ask).toHaveTextContent('Quick Stop');
    expect(ask).toHaveTextContent('Quick Stop Two');
    const until = within(ask).getByLabelText(/Old name used until/);
    await waitFor(() => expect(until).toHaveFocus());
    // Not after the agency's today, checked before sending.
    await u.clear(until);
    await u.type(until, '2999-01-01');
    await u.click(within(ask).getByRole('button', { name: 'Keep it and save' }));
    expect(until).toHaveAccessibleDescription(/cannot be after today/);
    expect(saveName).not.toHaveBeenCalled();
    await u.clear(until);
    await u.type(until, '2026-01-31');
    await u.click(within(ask).getByRole('button', { name: 'Keep it and save' }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({
      lastOrBusinessName: 'Quick Stop Two',
      keepPriorNameUntil: '2026-01-31',
    });

    // Refused for another field: the second save of the same new name keeps the answer, without asking again.
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(2));
    expect(screen.queryByRole('dialog', { name: 'Keep the old name as a prior name?' })).toBeNull();
    expect(saveName.mock.calls[1]?.[1]).toMatchObject({ keepPriorNameUntil: '2026-01-31' });
  });

  it('asks again for another new name, starting from today', async () => {
    const org = { ...base, nameType: 'Business', lastOrBusinessName: 'Quick Stop', firstName: null } as Name;
    saveName.mockRejectedValue(
      new ApiProblem(400, { code: 'validation', errors: { PrimaryPhone: ['Enter a valid phone number.'] } } as never),
    );
    const u = await open(org);
    const name = screen.getByRole('textbox', { name: /Organization name/ });
    await u.type(name, ' Two');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    let ask = await screen.findByRole('dialog', { name: 'Keep the old name as a prior name?' });
    // Today in the agency's zone, ready to accept.
    expect(within(ask).getByLabelText(/Old name used until/)).toHaveValue(todayIn('America/Chicago'));
    await u.click(within(ask).getByRole('button', { name: 'Save without keeping it' }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({ keepPriorNameUntil: null });

    // The answer was for "Quick Stop Two": another new name asks again.
    await u.type(name, 'x');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    ask = await screen.findByRole('dialog', { name: 'Keep the old name as a prior name?' });
    expect(ask).toHaveTextContent('Quick Stop Twox');
    expect(saveName).toHaveBeenCalledTimes(1);
  });

  it('asks again after the server refuses to keep the prior name, so it can be saved without it (1.13 PR 5b)', async () => {
    const org = { ...base, nameType: 'Business', lastOrBusinessName: 'Quick Stop', firstName: null } as Name;
    saveName
      .mockRejectedValueOnce(
        new ApiProblem(422, { code: 'name.prior-name.type', detail: 'No prior-name type.' } as never),
      )
      .mockResolvedValue({ ...org, version: 'v3', lastOrBusinessName: 'Quick Stop Two' });
    const u = await open(org);
    await u.type(screen.getByRole('textbox', { name: /Organization name/ }), ' Two');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    const ask = await screen.findByRole('dialog', { name: 'Keep the old name as a prior name?' });
    await u.click(within(ask).getByRole('button', { name: 'Keep it and save' }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));

    await u.click(screen.getByRole('button', { name: /^Save/ }));
    const again = await screen.findByRole('dialog', { name: 'Keep the old name as a prior name?' });
    await u.click(within(again).getByRole('button', { name: 'Save without keeping it' }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(2));
    expect(saveName.mock.calls[1]?.[1]).toMatchObject({
      lastOrBusinessName: 'Quick Stop Two',
      keepPriorNameUntil: null,
    });
  });

  it('closes the prior-name question unanswered when the lock lapses, and sends nothing (1.13 PR 5b)', async () => {
    const org = { ...base, nameType: 'Business', lastOrBusinessName: 'Quick Stop', firstName: null } as Name;
    const u = await open(org);
    await u.type(screen.getByRole('textbox', { name: /Organization name/ }), ' Two');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    expect(await screen.findByRole('dialog', { name: 'Keep the old name as a prior name?' })).toBeInTheDocument();
    act(() => lock.setMode('lapsed'));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: /prior name/ })).toBeNull());
    expect(saveName).not.toHaveBeenCalled();
  });

  it('puts a server validation error on its field', async () => {
    saveName.mockRejectedValueOnce(
      new ApiProblem(400, { code: 'validation', errors: { FirstName: ['First name is too long.'] } } as never),
    );
    const u = await open();
    await u.type(lastName(), 'x');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    expect(await screen.findByRole('textbox', { name: /First name/ })).toHaveAccessibleDescription(
      /First name is too long\./,
    );
    expect(screen.getByRole('link', { name: /First name is too long/ })).toBeInTheDocument();

    // A newer read while the user fixes it keeps the errors on their fields.
    act(() => client.setQueryData(['names', 'detail', base.id], { ...base, version: 'v9' }));
    await waitFor(() =>
      expect(screen.getByRole('textbox', { name: /First name/ })).toHaveAccessibleDescription(
        /First name is too long\./,
      ),
    );
    expect(lastName()).toHaveValue('Carterx');
  });

  it('saves over the version a description it recorded made, keeping what was typed and taking the new height', async () => {
    recordDescriptors.mockResolvedValue({ entryId: 'd1', profile: null });
    saveName.mockResolvedValue({ ...base, version: 'v3' });
    const u = await open({ ...base, version: 'v1', heightInches: 70 } as Name);
    // The form has a change of its own when the description is recorded.
    await u.type(lastName(), 'x');
    // The description made the name's newest version, with the new height.
    readName.mockResolvedValue({ ...base, version: 'v2', heightInches: 72 });
    await u.click(screen.getByRole('button', { name: 'Record a description' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record a description' });
    await u.type(within(dialog).getByRole('textbox', { name: 'Height' }), '6');
    await u.click(within(dialog).getByRole('button', { name: 'Record description' }));
    expect(await screen.findByText('Description recorded.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Height' })).toHaveValue('6\'0"'));
    expect(lastName()).toHaveValue('Carterx');

    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({ expectedVersion: 'v2', lastOrBusinessName: 'Carterx' });
  });

  it('keeps the version the edit began with when someone else had moved it before the description', async () => {
    recordDescriptors.mockResolvedValue({ entryId: 'd1', profile: null });
    const u = await open({ ...base, version: 'v1' } as Name);
    await u.type(lastName(), 'x');
    // A newer read arrives while the form has changes: the edit's base stays v1.
    act(() => client.setQueryData(['names', 'detail', base.id], { ...base, version: 'v5' }));
    readName.mockResolvedValue({ ...base, version: 'v6', heightInches: 72 });
    await u.click(screen.getByRole('button', { name: 'Record a description' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record a description' });
    await u.type(within(dialog).getByRole('textbox', { name: 'Height' }), '6');
    await u.click(within(dialog).getByRole('button', { name: 'Record description' }));
    expect(await screen.findByText('Description recorded.')).toBeInTheDocument();
    saveName.mockResolvedValue({ ...base, version: 'v7' });
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({ expectedVersion: 'v1' });
  });

  it('offers no second Save while a save is still being answered', async () => {
    saveName.mockResolvedValue({ ...base, lastOrBusinessName: 'Cartwright', version: 'v2' });
    const u = await open({ ...base, version: 'v1' } as Name);
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    // The read after the save gets no answer yet.
    readsOfRecord.mockImplementation(() => new Promise<Name>(() => {}));
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(await screen.findByRole('button', { name: /Saving/ })).toBeDisabled();
    await u.keyboard('{Alt>}s{/Alt}');
    await u.type(lastName(), '{Enter}');
    expect(saveName).toHaveBeenCalledTimes(1);
    expect(screen.queryByText('Someone saved a newer version of this name')).toBeNull();
    readsOfRecord.mockImplementation(() => Promise.resolve(record));
  });

  it('says "Name not found" on a later visit to a name deleted here, and reads nothing', async () => {
    const fresh = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    markNameDeleted(fresh, base.id);
    readsOfRecord.mockClear();
    render(
      <QueryClientProvider client={fresh}>
        <NameScreen id={base.id} />
      </QueryClientProvider>,
    );
    expect(await screen.findByRole('heading', { level: 1, name: 'Name not found' })).toBeInTheDocument();
    expect(readsOfRecord).not.toHaveBeenCalled();
    expect(fresh.getQueryCache().find({ queryKey: ['names', 'deleted', base.id] })?.gcTime).toBe(Infinity);
  });

  it('shows a refused read again instead of the name it can no longer open', async () => {
    await show();
    readsOfRecord.mockImplementationOnce(() =>
      Promise.reject(new ApiProblem(403, { title: 'Forbidden', detail: 'You may not read names.' } as never)),
    );
    await act(() => client.invalidateQueries({ queryKey: ['names', 'detail', base.id] }));
    expect(await screen.findByText(/Could not load the name/)).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 1, name: /Carter, Marcus$/ })).toBeNull();
  });

  it('shows a refused delete as a problem and stays on the name', async () => {
    deleteName.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'lock.held', title: 'Locked', detail: 'Another user holds the lock.' } as never),
    );
    const u = await open();
    await u.click(screen.getByRole('button', { name: 'Delete name' }));
    await u.click(screen.getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText(/Could not delete the name/)).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
    expect(lastName()).toBeInTheDocument();
  });

  it('after a take-over: says who took the lock, keeps the edits read only and guarded, and offers the newest version', async () => {
    const u = await open();
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    act(() => {
      lock.setTakenOver({
        userId: 'sup',
        displayName: 'Sgt. Diaz',
        takenAt: '2026-11-26T21:00:00Z',
        reason: 'Off shift',
      });
      lock.setMode('lost');
    });
    expect(screen.getByRole('alert')).toHaveTextContent(/Sgt\. Diaz took over your lock/);
    expect(screen.getByText(/Off shift/)).toBeInTheDocument();
    expect(lastName()).toHaveValue('Cartwright');
    expect(lastName()).toHaveAttribute('readonly');
    expect(screen.queryByRole('button', { name: /^Modify/ })).toBeNull();
    expect(screen.queryByText('Your changes are not saved')).toBeNull();
    expect(blocker.shouldBlock()).toBe(true);

    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    await u.click(screen.getByRole('button', { name: 'Discard and show the newest version' }));
    expect(screen.queryByRole('textbox', { name: /Last name/ })).toBeNull();
    expect(screen.getByRole('heading', { level: 1, name: /Carter, Marcus$/ })).toBeInTheDocument();
    expect(blocker.shouldBlock()).toBe(false);
  });

  it('shows the newest version when the newer one refused as stale holds exactly the edits', async () => {
    const u = await open({ ...base, version: 'v1' } as Name);
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    // Someone else saved the same change: the read after the refusal holds what is on screen.
    record = { ...base, lastOrBusinessName: 'Cartwright', version: 'v2' } as Name;
    saveName.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'Someone saved a newer version.' } as never),
    );
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    expect(await screen.findByRole('heading', { level: 1, name: /Cartwright, Marcus$/ })).toBeInTheDocument();
    const shown = await screen.findByText('The newest version of this name is shown.');
    await waitFor(() => expect(shown.closest('[tabindex="-1"]')).toHaveFocus());
    expect(screen.queryByText('Someone saved a newer version of this name')).toBeNull();
    expect(screen.queryByRole('textbox', { name: /Last name/ })).toBeNull();
    expect(blocker.shouldBlock()).toBe(false);
    expect(screen.getByRole('button', { name: /^Modify/ })).toBeInTheDocument();
  });

  it('does not call the record shown the newest version before the newer one is read', async () => {
    const u = await open({ ...base, version: 'v1' } as Name);
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    let refuse: (e: unknown) => void = () => undefined;
    saveName.mockImplementationOnce(() => new Promise((_, reject) => (refuse = reject)));
    let deliver: (n: Name) => void = () => undefined;
    readsOfRecord.mockImplementation(() => new Promise<Name>((resolve) => (deliver = resolve)));
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    // The edit typed back to the record as shown while the save is out: the refusal finds nothing changed on screen,
    // but the newer version has not been read yet.
    await u.clear(lastName());
    await u.type(lastName(), 'Carter');
    await act(async () =>
      refuse(new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'Someone saved a newer.' } as never)),
    );
    expect(screen.queryByText('The newest version of this name is shown.')).toBeNull();
    // Once it is, it is shown and said.
    await act(async () => deliver({ ...base, lastOrBusinessName: 'Carver', version: 'v2' } as Name));
    expect(await screen.findByRole('heading', { level: 1, name: /Carver, Marcus$/ })).toBeInTheDocument();
    expect(await screen.findByText('The newest version of this name is shown.')).toBeInTheDocument();
    expect(screen.queryByText('Someone saved a newer version of this name')).toBeNull();
  });

  it('does not take another version of the same name, read before the refusal, for the newer one', async () => {
    const u = await open({ ...base, version: 'v1' } as Name);
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    // A read during the edit holds the same name under another version: a copy of the name that had not caught up
    // with its last save gets a new version on every read, so a version that differs is not by itself a save.
    act(() => client.setQueryData(['names', 'detail', base.id], { ...base, version: 'copy-behind-1' }));
    let refuse: (e: unknown) => void = () => undefined;
    saveName.mockImplementationOnce(() => new Promise((_, reject) => (refuse = reject)));
    let deliver: (n: Name) => void = () => undefined;
    readsOfRecord.mockImplementation(() => new Promise<Name>((resolve) => (deliver = resolve)));
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    // Typed back to the name as shown while the save is out.
    await u.clear(lastName());
    await u.type(lastName(), 'Carter');
    await act(async () =>
      refuse(new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'Someone saved a newer.' } as never)),
    );
    expect(screen.queryByText('The newest version of this name is shown.')).toBeNull();
    // The read after the refusal is the newer one.
    await act(async () => deliver({ ...base, lastOrBusinessName: 'Carver', version: 'v2' } as Name));
    expect(await screen.findByRole('heading', { level: 1, name: /Carver, Marcus$/ })).toBeInTheDocument();
    expect(await screen.findByText('The newest version of this name is shown.')).toBeInTheDocument();
  });

  it('compares the newest read with the version the refused save sent, not the one on screen', async () => {
    const u = await open({ ...base, version: 'v1' } as Name);
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    // A newer version read during the edit: the edit keeps its base (v1), the screen now holds v2.
    record = { ...base, version: 'v2' } as Name;
    act(() => client.setQueryData(['names', 'detail', base.id], record));
    let refuse: (e: unknown) => void = () => undefined;
    saveName.mockImplementationOnce(() => new Promise((_, reject) => (refuse = reject)));
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({ expectedVersion: 'v1' });
    // Typed back to v2 as shown while the save is out; v2 is the version the refusal was about.
    await u.clear(lastName());
    await u.type(lastName(), 'Carter');
    await act(async () =>
      refuse(new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'Someone saved a newer.' } as never)),
    );
    expect(await screen.findByText('The newest version of this name is shown.')).toBeInTheDocument();
    expect(screen.queryByText('Someone saved a newer version of this name')).toBeNull();
    expect(screen.getByRole('button', { name: /^Modify/ })).toBeInTheDocument();
  });

  it('sends the version the edit began with, and shows a newer one saved meanwhile as a lost lock', async () => {
    const u = await open({ ...base, version: 'v1' } as Name);
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    // A read during the edit (the window regained focus) brings a newer version: the save still sends the first.
    act(() => client.setQueryData(['names', 'detail', base.id], { ...base, version: 'v2' }));
    saveName.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'Someone saved a newer version.' } as never),
    );
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({ lastOrBusinessName: 'Cartwright', expectedVersion: 'v1' });

    // As a lost lock: said and focused, the edits read only and guarded, no Save, no Modify.
    const message = await screen.findByText('Someone saved a newer version of this name');
    await waitFor(() => expect(message.closest('[tabindex="-1"]')).toHaveFocus());
    expect(lastName()).toHaveValue('Cartwright');
    expect(lastName()).toHaveAttribute('readonly');
    expect(screen.queryByRole('button', { name: /^Save/ })).toBeNull();
    expect(screen.queryByRole('button', { name: /^Modify/ })).toBeNull();
    expect(screen.queryByText('Your changes are not saved')).toBeNull();
    expect(lock.stopEditing).toHaveBeenCalled();
    expect(blocker.shouldBlock()).toBe(true);
    // Nor by its shortcut.
    await u.keyboard('{Alt>}m{/Alt}');
    expect(lastName()).toHaveAttribute('readonly');

    // A failed read of the newest version keeps the edits and the message, and says why.
    readName.mockRejectedValueOnce(new ApiProblem(503, { title: 'Unavailable', detail: 'Try again.' } as never));
    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    await u.click(screen.getByRole('button', { name: 'Discard and show the newest version' }));
    expect(await screen.findByText(/Could not read the newest version/)).toBeInTheDocument();
    expect(lastName()).toHaveValue('Cartwright');
    expect(screen.getByText('Someone saved a newer version of this name')).toBeInTheDocument();

    // The newest version, read again, replaces them once confirmed, is said and focused, and the next edit begins
    // from it.
    record = { ...base, lastOrBusinessName: 'Carver', version: 'v3' } as Name;
    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    await u.click(screen.getByRole('button', { name: 'Discard and show the newest version' }));
    expect(await screen.findByRole('heading', { level: 1, name: /Carver, Marcus$/ })).toBeInTheDocument();
    const shown = screen.getByText('The newest version of this name is shown.');
    await waitFor(() => expect(shown.closest('[tabindex="-1"]')).toHaveFocus());
    expect(screen.queryByText('Someone saved a newer version of this name')).toBeNull();
    expect(screen.queryByText(/Could not read the newest version/)).toBeNull();
    expect(blocker.shouldBlock()).toBe(false);

    saveName.mockResolvedValueOnce({ ...base, firstName: 'Mark', lastOrBusinessName: 'Carver', version: 'v4' });
    await u.click(screen.getByRole('button', { name: /^Modify/ }));
    const first = screen.getByRole('textbox', { name: /First name/ });
    await u.clear(first);
    await u.type(first, 'Mark');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(2));
    expect(saveName.mock.calls[1]?.[1]).toMatchObject({ lastOrBusinessName: 'Carver', expectedVersion: 'v3' });
  });

  it('takes a newer read into the fields the user has not changed, and keeps what they typed', async () => {
    saveName.mockResolvedValue({ ...base, version: 'v3' });
    const u = await open({ ...base, version: 'v1' } as Name);
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    act(() => client.setQueryData(['names', 'detail', base.id], { ...base, firstName: 'Mark', version: 'v2' }));
    const first = screen.getByRole('textbox', { name: /First name/ });
    await waitFor(() => expect(first).toHaveValue('Mark'));
    expect(lastName()).toHaveValue('Cartwright');
    // Still unsaved: leaving asks first.
    expect(blocker.shouldBlock()).toBe(true);
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    // The version stays the one the edit began with.
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({
      lastOrBusinessName: 'Cartwright',
      firstName: 'Mark',
      expectedVersion: 'v1',
    });
  });

  it('shows a delete the lock refuses only in the banner, not twice', async () => {
    deleteName.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'record.lock.taken-over', title: 'Taken over', detail: 'Taken over.' } as never),
    );
    const u = await open();
    await u.click(screen.getByRole('button', { name: 'Delete name' }));
    await u.click(screen.getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(deleteName).toHaveBeenCalled());
    expect(screen.queryByText(/Could not delete the name/)).toBeNull();
  });
});

describe('photos and merges while editing (classic retirement B8c)', () => {
  it('offers the photos while the lock is held, and the undo of a merge only once it is released', async () => {
    user.permissions = [...allPermissions, 'records.write', 'name.merge'];
    merges = [
      {
        mergeId: 'm1',
        survivorNameId: base.id,
        survivorRecordNumber: 10000,
        retiredNameId: 'r',
        retiredRecordNumber: 10002,
        mergedAtUtc: '2026-12-01T18:00:00',
        mergedByUserId: 'u',
        reason: 'Same person.',
        evidence: [],
        unmergedAtUtc: null,
        unmergedByUserId: null,
        unmergeReason: null,
        canUndo: true,
        isUndone: false,
      },
    ];
    await show();
    expect(await screen.findByText('Press Modify to add, change or remove photos.')).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: /Undo merge of/ })).toBeInTheDocument();
    const u = userEvent.setup();
    await u.click(screen.getByRole('button', { name: /^Modify/ }));
    expect(await screen.findByRole('button', { name: 'Add a photo' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Undo merge of/ })).toBeNull();
    expect(screen.getByText('Save or release the name to undo this merge.')).toBeInTheDocument();
    // Changes still unsaved once the lock has gone (lost, not got back) hold the undo back too; the photos wait for
    // the lock.
    await u.type(lastName(), 'x');
    act(() => lock.setMode('view'));
    expect(screen.getByText('Save or release the name to undo this merge.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a photo' })).toBeNull();
    // Discarded: the undo is offered again.
    await u.click(screen.getByRole('button', { name: 'Discard changes' }));
    expect(await screen.findByRole('button', { name: /Undo merge of/ })).toBeInTheDocument();
  });

  it('neither offers the photos nor asks for Modify once a save is refused as stale or the lock is taken over', async () => {
    user.permissions = [...allPermissions, 'records.write'];
    let u = await open({ ...base, version: 'v1' } as Name);
    expect(await screen.findByRole('button', { name: 'Add a photo' })).toBeInTheDocument();
    await u.clear(lastName());
    await u.type(lastName(), 'Cartwright');
    record = { ...base, lastOrBusinessName: 'Carver', version: 'v2' } as Name;
    saveName.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'Someone saved a newer version.' } as never),
    );
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    expect(await screen.findByText('Someone saved a newer version of this name')).toBeInTheDocument();
    // Modify is not offered until the newest version is shown: the photo card does not ask for it.
    expect(screen.queryByRole('button', { name: 'Add a photo' })).toBeNull();
    expect(screen.queryByText('Press Modify to add, change or remove photos.')).toBeNull();
    cleanup();

    u = await open();
    expect(await screen.findByRole('button', { name: 'Add a photo' })).toBeInTheDocument();
    act(() => {
      lock.setTakenOver({
        userId: 'sup',
        displayName: 'Sgt. Diaz',
        takenAt: '2026-11-26T21:00:00Z',
        reason: 'Off shift',
      });
      lock.setMode('lost');
    });
    expect(screen.queryByRole('button', { name: 'Add a photo' })).toBeNull();
    expect(screen.queryByText('Press Modify to add, change or remove photos.')).toBeNull();
  });
});

describe('proposed updates on the name', () => {
  const waiting = {
    id: 'p1',
    source: 'AutoLink',
    proposedAtUtc: '2026-12-01T18:00:00Z',
    proposedByUserId: null,
    proposedByAgencyId: 'a',
    fields: ['First name', 'Social Security number'],
    values: { firstName: 'Mark', socialSecurityNumber: '***-**-4321' },
  };

  it('copies one into the form under the lock; its save sends the proposed SSN by its id and marks it applied before the release', async () => {
    proposals = [waiting];
    const order: string[] = [];
    saveName.mockImplementation(() => {
      order.push('save');
      return Promise.resolve({ ...base, firstName: 'Mark', socialSecurityNumber: '***-**-4321' });
    });
    resolveProposal.mockImplementation(() => {
      order.push('resolve');
      proposals = [];
      return Promise.resolve();
    });
    lock.stopEditing.mockImplementation(() => order.push('release'));
    await show();
    const card = await screen.findByRole('region', { name: 'Proposed updates' });
    const row = within(card).getByRole('row', { name: /First name/ });
    expect(row).toHaveTextContent('Marcus');
    expect(row).toHaveTextContent('Mark');
    // Both SSNs masked, as the API answers them.
    expect(within(card).getByRole('row', { name: /SSN/ })).toHaveTextContent('***-**-6789***-**-4321');

    const u = userEvent.setup();
    await u.click(within(card).getByRole('button', { name: 'Copy into the record' }));
    await waitFor(() => expect(within(card).getByText(/Copied into the form/)).toHaveFocus());
    expect(screen.getByRole('textbox', { name: /First name/ })).toHaveValue('Mark');
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveValue('***-**-4321');
    expect(screen.getByText('From the proposed update.')).toBeInTheDocument();

    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(resolveProposal).toHaveBeenCalledWith('p1', true));
    const body = saveName.mock.calls[0]?.[1] as Record<string, unknown>;
    expect(body).toMatchObject({
      firstName: 'Mark',
      socialSecurityNumber: '***-**-4321',
      socialSecurityNumberProposalId: 'p1',
    });
    expect(await screen.findByText('Saved. The proposed update was applied to the record.')).toBeInTheDocument();
    expect(order).toEqual(['save', 'resolve', 'release']);
    await waitFor(() => expect(screen.queryByRole('region', { name: 'Proposed updates' })).toBeNull());
  });

  it('leaves one waiting when the record is released unsaved, and Dismiss asks first', async () => {
    proposals = [waiting];
    await show();
    const u = userEvent.setup();
    const card = await screen.findByRole('region', { name: 'Proposed updates' });
    await u.click(within(card).getByRole('button', { name: 'Copy into the record' }));
    await screen.findByText(/Copied into the form/);
    // The SSN can be put aside: back to the stored number.
    await u.click(screen.getByRole('button', { name: 'Keep current' }));
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveValue('***-**-6789');
    await u.click(screen.getByRole('button', { name: /^Release/ }));
    await u.click(await screen.findByRole('button', { name: 'Discard and release' }));
    expect(await within(card).findByRole('button', { name: 'Copy into the record' })).toBeInTheDocument();
    expect(resolveProposal).not.toHaveBeenCalled();

    resolveProposal.mockImplementation(() => {
      proposals = [];
      return Promise.resolve();
    });
    await u.click(within(card).getByRole('button', { name: 'Dismiss' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Dismiss these details?' });
    await u.click(within(dialog).getByRole('button', { name: 'Dismiss' }));
    await waitFor(() => expect(resolveProposal).toHaveBeenCalledWith('p1', false));
    expect(await screen.findByText('Proposed update dismissed. The record was not changed.')).toBeInTheDocument();
    expect(saveName).not.toHaveBeenCalled();
  });

  it('copies nothing when the lock is not got', async () => {
    proposals = [waiting];
    lock.startResult = 'view';
    await show();
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Copy into the record' }));
    expect(screen.getByRole('button', { name: 'Copy into the record' })).toBeInTheDocument();
    expect(screen.queryByText(/Copied into the form/)).toBeNull();
    expect(screen.queryByRole('textbox', { name: /First name/ })).toBeNull();
  });

  it('keeps the copied one through the possible-duplicate review, and marks it applied once Save anyway saves', async () => {
    proposals = [waiting];
    saveName
      .mockRejectedValueOnce(
        new ApiProblem(409, { code: 'name.possible-duplicate', matches: [{ candidate, action: 1 }] } as never),
      )
      .mockResolvedValueOnce({ ...base, firstName: 'Mark' });
    await show();
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Copy into the record' }));
    await screen.findByText(/Copied into the form/);
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    const anyway = await screen.findByRole('button', { name: 'Save anyway' });
    expect(resolveProposal).not.toHaveBeenCalled();
    await u.click(screen.getByText(/I have checked these records/));
    await u.click(anyway);
    await waitFor(() => expect(resolveProposal).toHaveBeenCalledWith('p1', true));
    expect(resolveProposal).toHaveBeenCalledTimes(1);
    expect(saveName.mock.calls[1]?.[1]).toMatchObject({ socialSecurityNumberProposalId: 'p1' });
  });

  it('says so when a dismissal is refused, and the update stays', async () => {
    proposals = [waiting];
    resolveProposal.mockRejectedValue(new Error('The connection was lost.'));
    await show();
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Dismiss' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Dismiss these details?' });
    await u.click(within(dialog).getByRole('button', { name: 'Dismiss' }));
    const refusal = await screen.findByText('Could not dismiss the proposed update');
    await waitFor(() => expect(refusal.closest('[tabindex="-1"]')).toHaveFocus());
    expect(screen.getByRole('button', { name: 'Copy into the record' })).toBeInTheDocument();
  });

  it('copies one at a time: another waits for the save', async () => {
    proposals = [waiting, { ...waiting, id: 'p2', values: { middleName: 'James' } }];
    await show();
    // Entered in the same minute by the same user: numbered, so neither the headings nor the tables' regions share a name.
    expect(await screen.findByRole('heading', { name: /^Update 1 of 2: entered / })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: /^Update 2 of 2: entered / })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Details of proposed update 1' })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Details of proposed update 2' })).toBeInTheDocument();
    const u = userEvent.setup();
    const copies = await screen.findAllByRole('button', { name: 'Copy into the record' });
    expect(copies).toHaveLength(2);
    const [first] = copies;
    if (!first) throw new Error('no Copy button');
    await u.click(first);
    await screen.findByText(/Copied into the form/);
    expect(screen.queryByRole('button', { name: 'Copy into the record' })).toBeNull();
    expect(
      screen.getByText('One at a time: this one can be copied in once the record is saved, or its changes are let go.'),
    ).toBeInTheDocument();
  });

  it('reads the record again when Copy takes the lock, and saves over that version', async () => {
    proposals = [waiting];
    saveName.mockResolvedValue({ ...base, firstName: 'Mark', version: 'v3' });
    await show({ ...base, version: 'v1' } as Name);
    // The holder saved and let go since this screen read the name; nothing has read it again here.
    record = { ...base, lastOrBusinessName: 'Carver', version: 'v2' } as Name;
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Copy into the record' }));
    await screen.findByText(/Copied into the form/);
    expect(readName).toHaveBeenCalledWith(base.id);
    expect(screen.getByRole('textbox', { name: /Last name/ })).toHaveValue('Carver');
    expect(screen.getByRole('textbox', { name: /First name/ })).toHaveValue('Mark');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({
      expectedVersion: 'v2',
      lastOrBusinessName: 'Carver',
      firstName: 'Mark',
    });
  });

  it('offers no copy while a save is under way, since that save would not carry it', async () => {
    proposals = [waiting];
    let finish: (n: Name) => void = () => {};
    saveName.mockImplementation(() => new Promise<Name>((resolve) => (finish = resolve)));
    const u = await open();
    await u.type(lastName(), 'x');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Copy into the record' })).toBeDisabled());
    act(() => finish({ ...base, lastOrBusinessName: 'Carterx' }));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Copy into the record' })).toBeEnabled();
  });

  it('keeps edits kept through a lapse when Copy takes the lock again, and the version they began from', async () => {
    proposals = [waiting];
    saveName.mockResolvedValue({ ...base, firstName: 'Mark', version: 'v3' });
    const u = await open({ ...base, version: 'v1' } as Name);
    await u.type(lastName(), 'x');
    act(() => lock.setMode('lapsed'));
    record = { ...base, lastOrBusinessName: 'Carver', version: 'v2' } as Name;
    await u.click(screen.getByRole('button', { name: 'Copy into the record' }));
    await screen.findByText(/Copied into the form/);
    // Not read again over the edits: a save over a version someone saved meanwhile is refused as stale instead.
    expect(readName).not.toHaveBeenCalled();
    expect(lastName()).toHaveValue('Carterx');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({
      expectedVersion: 'v1',
      lastOrBusinessName: 'Carterx',
      firstName: 'Mark',
    });
  });

  it('sends a number typed over the proposed SSN, and no proposal for it', async () => {
    proposals = [waiting];
    saveName.mockResolvedValue({ ...base, firstName: 'Mark', socialSecurityNumber: '***-**-1111' });
    await show();
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Copy into the record' }));
    await screen.findByText(/Copied into the form/);
    await u.click(screen.getByRole('button', { name: 'Type another' }));
    const ssn = screen.getByRole('textbox', { name: 'SSN' });
    expect(ssn).toHaveValue('');
    expect(ssn).toHaveFocus();
    await u.type(ssn, '123-45-1111');
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({
      firstName: 'Mark',
      socialSecurityNumber: '123-45-1111',
      socialSecurityNumberProposalId: null,
    });
  });

  it('offers no Keep current for a proposed SSN when the name holds none', async () => {
    proposals = [waiting];
    await show({ ...base, socialSecurityNumber: null } as Name);
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Copy into the record' }));
    await screen.findByText(/Copied into the form/);
    expect(screen.getByRole('textbox', { name: 'SSN' })).toHaveValue('***-**-4321');
    expect(screen.getByRole('button', { name: 'Type another' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Keep current' })).toBeNull();
  });

  it('starts one copy at a time, and names the update a dismissal is about', async () => {
    proposals = [waiting, { ...waiting, id: 'p2', values: { middleName: 'James' } }];
    await show();
    const u = userEvent.setup();
    const [, second] = await screen.findAllByRole('button', { name: 'Dismiss' });
    if (!second) throw new Error('two proposals expected');
    await u.click(second);
    expect(await screen.findByRole('alertdialog', { name: 'Dismiss update 2 of 2?' })).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Keep' }));

    // The record is still being read again after the lock was got.
    let read: (n: Name) => void = () => {};
    readName.mockImplementation(() => new Promise<Name>((resolve) => (read = resolve)));
    const [first] = screen.getAllByRole('button', { name: 'Copy into the record' });
    if (!first) throw new Error('two proposals expected');
    await u.click(first);
    await waitFor(() => expect(readName).toHaveBeenCalledTimes(1));
    for (const copy of screen.getAllByRole('button', { name: 'Copy into the record' })) expect(copy).toBeDisabled();
    act(() => read(base));
    expect(await screen.findByText(/Copied into the form/)).toBeInTheDocument();
    expect(readName).toHaveBeenCalledTimes(1);
  });

  it('says so when the record was saved but the proposal could not be marked applied', async () => {
    proposals = [waiting];
    saveName.mockResolvedValue({ ...base, firstName: 'Mark' });
    resolveProposal.mockRejectedValue(new ApiProblem(422, { code: 'rule', detail: 'Already closed.' } as never));
    await show();
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Copy into the record' }));
    await screen.findByText(/Copied into the form/);
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    expect(
      await screen.findByText('The name was saved, but the proposed update could not be marked applied'),
    ).toBeInTheDocument();
    expect(screen.queryByText(/The proposed update was applied/)).toBeNull();
  });

  it('shows them to a reader who may not change the name, with nothing to press', async () => {
    proposals = [waiting];
    user.permissions = ['name.read'];
    await show();
    const card = await screen.findByRole('region', { name: 'Proposed updates' });
    expect(within(card).getByRole('row', { name: /First name/ })).toBeInTheDocument();
    expect(within(card).queryByRole('button')).toBeNull();
  });
});

describe('the addresses under the lock', () => {
  const housed = { ...base, primaryLocationId: 'loc-1', secondaryLocationId: null } as Name;

  it('clears or keeps the addresses as chosen', async () => {
    user.permissions = [...allPermissions, 'location.read'];
    saveName.mockResolvedValue({ ...housed, primaryLocationId: null });
    const u = await open(housed);
    const picker = screen.getByRole('button', { name: 'Clear the primary address' }).parentElement as HTMLElement;
    expect(await within(picker).findByText('100 Main St')).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Clear the primary address' }));
    expect(screen.getByRole('combobox', { name: 'Primary address' })).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({ primaryLocationId: null, secondaryLocationId: null });
  });

  it('sends them back as read for a role that cannot search locations', async () => {
    saveName.mockResolvedValue(housed);
    const u = await open(housed);
    expect(
      screen.getAllByText('Your role cannot search or read locations, so one cannot be chosen here.'),
    ).toHaveLength(2);
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveName).toHaveBeenCalledTimes(1));
    expect(saveName.mock.calls[0]?.[1]).toMatchObject({ primaryLocationId: 'loc-1', secondaryLocationId: null });
  });
});
