// The new-name form mounted with the agency settings as fixtures: the router, the session and the API are replaced,
// so this checks what the screen sends and shows from what the server answers.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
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
  organizationRequiredFields: ['Type'] as string[],
};
const allPermissions = ['name.read', 'name.write', 'records.read'];
const user = { userId: 'me', permissions: allPermissions };
const blocker: { shouldBlock: () => boolean } = { shouldBlock: () => false };

const createName = vi.fn();
const findMatches = vi.fn();
const readLicenceScan = vi.fn();
const addLicenceAddress = vi.fn();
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
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () => Promise.resolve(type === 'NameIdentifierType' ? identifierTypes : []),
  }),
  organizationTypesQuery: {
    queryKey: ['organization-types'],
    queryFn: () => readOrganizationTypes(),
  },
  createName: (...args: unknown[]) => createName(...args) as unknown,
  findMatches: (...args: unknown[]) => findMatches(...args) as unknown,
  readLicenceScan: (...args: unknown[]) => readLicenceScan(...args) as unknown,
  addLicenceAddress: (...args: unknown[]) => addLicenceAddress(...args) as unknown,
}));

const readOrganizationTypes = vi.fn<() => Promise<unknown>>();
const organizationTypes = [
  { code: 'Business', label: 'Business' },
  { code: 'FinancialInstitution', label: 'Financial institution' },
  { code: 'Other', label: 'Other' },
];
const identifierTypes = [
  { id: 'fein', value: 'FEIN', label: 'Federal employer identification number' },
  { id: 'oln', value: 'OLN', label: 'Operator license number' },
  { id: 'soc', value: 'SOC', label: 'Social Security number' },
];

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
  readLicenceScan.mockReset();
  addLicenceAddress.mockReset();
  user.permissions = allPermissions;
  settings.organizationRequiredFields = ['Type'];
  readOrganizationTypes.mockReset().mockImplementation(() => Promise.resolve(organizationTypes));
});

describe('the new-name form', () => {
  it('starts from what was searched for, and passes axe', async () => {
    const { container } = show({ last: 'Carter', dob: '1994-03-12' });
    expect(lastName()).toHaveValue('Carter');
    expect(screen.getByLabelText(/Date of birth/)).toHaveValue('1994-03-12');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks the on-screen keyboard for a phone pad and digits on the phone, height and weight fields', () => {
    show({});
    for (const name of ['Primary phone', 'Other phone']) {
      expect(screen.getByLabelText(name)).toHaveAttribute('type', 'tel');
    }
    for (const name of ['Height', 'Weight (lb)']) {
      expect(screen.getByLabelText(name)).toHaveAttribute('inputmode', 'numeric');
    }
    expect(lastName()).toHaveAttribute('autocapitalize', 'words');
    expect(lastName()).toHaveAttribute('spellcheck', 'false');
    expect(screen.getByRole('textbox', { name: 'FBI number' })).toHaveAttribute('autocapitalize', 'characters');
  });

  it('keeps Create and Cancel in the bar at the bottom, Create still sending the form it stands outside of', () => {
    show({});
    const bar = screen.getByRole('group', { name: 'Create the name' });
    expect(
      within(bar)
        .getAllByRole('button')
        .map((b) => b.textContent),
    ).toHaveLength(2);
    const create = within(bar).getByRole('button', { name: /^Create name/ });
    expect(create).toHaveAttribute('type', 'submit');
    expect((create as HTMLButtonElement).form).toBe(lastName().closest('form'));
    expect(lastName().closest('form')).not.toContainElement(bar);
  });

  it('puts the unidentified-person box before the name fields', () => {
    show({});
    const box = screen.getByRole('checkbox', { name: /Unidentified person/ });
    expect(box.compareDocumentPosition(lastName()) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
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

// A made-up card: no real person's data.
const card = {
  success: true,
  error: null,
  documentType: 'DL',
  lastName: 'Testcase',
  firstName: 'Jordan',
  middleName: null,
  dateOfBirth: '1990-02-03T00:00:00',
  heightInches: 70,
  weightLbs: 180,
  driversLicenseNumber: 'T0000001',
  driversLicenseStateId: 'state-1',
  sexId: 'sex-1',
  issueDate: '2024-05-06T00:00:00',
  isExpired: false,
  isUnder21: false,
  warnings: ['The card has no race.'],
  fields: [{ label: 'Last name', value: 'Testcase', filled: true, note: null }],
  address: {
    street1: '1 Example Way',
    street2: null,
    city: 'Sampletown',
    stateId: 'state-1',
    postalCode: '00000',
    countryId: 'country-1',
    oneLine: '1 Example Way, Sampletown 00000',
  },
};
const scanBox = () => screen.getByRole('textbox', { name: /Scanned barcode/ });

describe('Scan licence', () => {
  it('fills the form from the card, clears the box, and adds the address after creating', async () => {
    readLicenceScan.mockResolvedValue(card);
    createName.mockResolvedValue({
      recordNumber: 10060,
      linkedToExisting: false,
      detailsProposed: [],
      name: { id: 'n1' },
    });
    addLicenceAddress.mockResolvedValue({});
    const u = userEvent.setup();
    show();
    await u.type(scanBox(), 'FAKE-BARCODE-TEXT');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    expect(readLicenceScan).toHaveBeenCalledWith('FAKE-BARCODE-TEXT');
    expect(await screen.findByText('1 Example Way, Sampletown 00000')).toBeInTheDocument();
    expect(scanBox()).toHaveValue('');
    expect(lastName()).toHaveValue('Testcase');
    expect(screen.getByRole('textbox', { name: 'First name' })).toHaveValue('Jordan');
    expect(screen.getByLabelText(/Date of birth/)).toHaveValue('1990-02-03');
    expect(screen.getByText('The card has no race.')).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(createName.mock.calls[0]?.[0]).toMatchObject({ heightInches: 70, driversLicenseNumber: 'T0000001' });
    expect(addLicenceAddress).toHaveBeenCalledWith('n1', card.address, card.issueDate);
  });

  it('shows the server’s error when the card cannot be read, and fills nothing', async () => {
    readLicenceScan.mockResolvedValue({ success: false, error: 'That is not a driver licence barcode.' });
    const u = userEvent.setup();
    show();
    await u.type(scanBox(), 'garbage');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    expect(await screen.findByText('That is not a driver licence barcode.')).toBeInTheDocument();
    expect(lastName()).toHaveValue('');
  });

  it('does not add the address when the box is unticked', async () => {
    readLicenceScan.mockResolvedValue(card);
    createName.mockResolvedValue({
      recordNumber: 10061,
      linkedToExisting: false,
      detailsProposed: [],
      name: { id: 'n2' },
    });
    const u = userEvent.setup();
    show();
    await u.type(scanBox(), 'x');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    await u.click(await screen.findByRole('checkbox', { name: /Add it to the name/ }));
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(addLicenceAddress).not.toHaveBeenCalled();
  });

  it('keeps the new name and says why when the address is refused', async () => {
    readLicenceScan.mockResolvedValue(card);
    createName.mockResolvedValue({
      recordNumber: 10062,
      linkedToExisting: false,
      detailsProposed: [],
      name: { id: 'n3' },
    });
    addLicenceAddress.mockRejectedValue(
      new ApiProblem(403, { code: 'forbidden', detail: 'Needs location.write.' } as never),
    );
    const u = userEvent.setup();
    show();
    await u.type(scanBox(), 'x');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    await screen.findByText('1 Example Way, Sampletown 00000');
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    expect(await screen.findByText(/Name No\. 10062 was created, but the address/)).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
    await u.click(screen.getByRole('button', { name: 'Open the name' }));
    expect(navigate).toHaveBeenCalledWith({ to: '/names/$nameId', params: { nameId: 'n3' } });
  });

  it('disables Create after the address was refused, so the name is not created twice', async () => {
    readLicenceScan.mockResolvedValue(card);
    createName.mockResolvedValue({
      recordNumber: 10063,
      linkedToExisting: false,
      detailsProposed: [],
      name: { id: 'n4' },
    });
    addLicenceAddress.mockRejectedValue(new ApiProblem(403, { code: 'forbidden' } as never));
    const u = userEvent.setup();
    show();
    await u.type(scanBox(), 'x');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    await screen.findByText('1 Example Way, Sampletown 00000');
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await screen.findByText(/Name No\. 10063 was created/);
    expect(screen.getByRole('button', { name: /Create name/ })).toBeDisabled();
    expect(createName).toHaveBeenCalledTimes(1);
  });

  it('does not add the address after Clear results, or for an existing record automatic linking used', async () => {
    readLicenceScan.mockResolvedValue(card);
    createName.mockResolvedValue({
      recordNumber: 10064,
      linkedToExisting: false,
      detailsProposed: [],
      name: { id: 'n5' },
    });
    const u = userEvent.setup();
    show();
    await u.type(scanBox(), 'x');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    await screen.findByText('1 Example Way, Sampletown 00000');
    await u.click(screen.getByRole('button', { name: 'Clear results' }));
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(addLicenceAddress).not.toHaveBeenCalled();

    navigate.mockReset();
    createName.mockResolvedValue({
      recordNumber: 10000,
      linkedToExisting: true,
      detailsProposed: [],
      name: { id: 'n6' },
    });
    await u.type(scanBox(), 'y');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    await screen.findByText('1 Example Way, Sampletown 00000');
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(addLicenceAddress).not.toHaveBeenCalled();
  });

  it('reads a scanner’s burst by itself once typing pauses', async () => {
    readLicenceScan.mockResolvedValue(card);
    const u = userEvent.setup();
    show();
    await u.click(scanBox());
    await u.paste('A'.repeat(30));
    await waitFor(() => expect(readLicenceScan).toHaveBeenCalledWith('A'.repeat(30)));
    expect(await screen.findByText('1 Example Way, Sampletown 00000')).toBeInTheDocument();
  });

  it('keeps Create off while a scan is being read, and a Clear drops a scan that is waiting', async () => {
    let finish: (v: unknown) => void = () => {};
    readLicenceScan.mockReturnValue(new Promise((r) => (finish = r)));
    const u = userEvent.setup();
    show({ last: 'Carter' });
    await u.type(scanBox(), 'x');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    expect(screen.getByRole('button', { name: /Create name/ })).toBeDisabled();
    finish(card);
    await screen.findByText('1 Example Way, Sampletown 00000');
    expect(screen.getByRole('button', { name: /Create name/ })).toBeEnabled();

    readLicenceScan.mockClear();
    await u.click(scanBox());
    await u.paste('B'.repeat(30));
    await u.click(screen.getByRole('button', { name: 'Clear results' }));
    await new Promise((r) => setTimeout(r, 600));
    expect(readLicenceScan).not.toHaveBeenCalled();
  });

  // The four cases of the classic panel's tests (DriversLicenseScanPanelTests, removed with NameCreate.razor in classic
  // retirement A2): the page keeps the last scan to add the card's address once the name exists, so a scan the panel
  // drops must be dropped by the page too, or card A's address is added to whoever is created next.
  const cardB = {
    ...card,
    lastName: 'Secondcard',
    address: { ...card.address, street1: '2 Sample Road', oneLine: '2 Sample Road, Sampletown 00000' },
  };
  const created = (id: string) => ({ recordNumber: 10070, linkedToExisting: false, detailsProposed: [], name: { id } });

  it('reads one scan at a time, so an earlier scan never finishes after a later one', async () => {
    let finishA: (v: unknown) => void = () => {};
    let finishB: (v: unknown) => void = () => {};
    readLicenceScan
      .mockReturnValueOnce(new Promise((r) => (finishA = r)))
      .mockReturnValueOnce(new Promise((r) => (finishB = r)));
    createName.mockResolvedValue(created('n7'));
    addLicenceAddress.mockResolvedValue({});
    const u = userEvent.setup();
    show();
    await u.type(scanBox(), 'card A');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    // A second card scanned while the first is read waits for it: no second read starts.
    await u.click(scanBox());
    await u.paste('B'.repeat(30));
    await u.click(screen.getByRole('button', { name: /Read/ }));
    expect(readLicenceScan).toHaveBeenCalledTimes(1);

    finishA(card);
    await waitFor(() => expect(readLicenceScan).toHaveBeenCalledTimes(2));
    expect(readLicenceScan).toHaveBeenLastCalledWith('B'.repeat(30));
    finishB(cardB);
    expect(await screen.findByText('2 Sample Road, Sampletown 00000')).toBeInTheDocument();
    expect(lastName()).toHaveValue('Secondcard');
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(addLicenceAddress).toHaveBeenCalledTimes(1));
    expect(addLicenceAddress).toHaveBeenCalledWith('n7', cardB.address, cardB.issueDate);
  });

  it.each([
    ['cannot be read', () => Promise.resolve({ success: false, error: 'That is not a driver licence barcode.' })],
    ['fails', () => Promise.reject(new ApiProblem(500, { code: 'server-error' } as never))],
  ])('forgets the earlier card when a later scan %s, so its address is not added', async (_case, second) => {
    readLicenceScan.mockResolvedValueOnce(card).mockImplementationOnce(second);
    createName.mockResolvedValue(created('n8'));
    const u = userEvent.setup();
    show();
    await u.type(scanBox(), 'card A');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    await screen.findByText('1 Example Way, Sampletown 00000');
    await u.type(scanBox(), 'garbage');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    await waitFor(() => expect(screen.queryByText('1 Example Way, Sampletown 00000')).not.toBeInTheDocument());
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(addLicenceAddress).not.toHaveBeenCalled();
  });

  it('drops a scan still being read when Clear results is pressed', async () => {
    let finishB: (v: unknown) => void = () => {};
    readLicenceScan.mockResolvedValueOnce(card).mockReturnValueOnce(new Promise((r) => (finishB = r)));
    createName.mockResolvedValue(created('n9'));
    const u = userEvent.setup();
    show();
    await u.type(scanBox(), 'card A');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    await screen.findByText('1 Example Way, Sampletown 00000');
    await u.type(scanBox(), 'card B');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    expect(readLicenceScan).toHaveBeenCalledTimes(2);
    await u.click(screen.getByRole('button', { name: 'Clear results' }));
    expect(screen.getByRole('button', { name: 'Reading…' })).toBeInTheDocument();

    finishB(cardB);
    // The read is over once its button reads "Read scan" again; its answer was dropped.
    expect(await screen.findByRole('button', { name: 'Read scan' })).toBeInTheDocument();
    expect(screen.queryByText('2 Sample Road, Sampletown 00000')).not.toBeInTheDocument();
    expect(lastName()).toHaveValue('Testcase');
    await waitFor(() => expect(screen.getByRole('button', { name: /Create name/ })).toBeEnabled());
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(addLicenceAddress).not.toHaveBeenCalled();
  });

  it('passes axe with a scan read', async () => {
    readLicenceScan.mockResolvedValue(card);
    const u = userEvent.setup();
    const { container } = show();
    await u.type(scanBox(), 'x');
    await u.click(screen.getByRole('button', { name: 'Read scan' }));
    await screen.findByText('1 Example Way, Sampletown 00000');
    expect((await axe(container)).violations).toEqual([]);
  });
});

describe('a new organization (roadmap 1.13 PR 5a)', () => {
  const asOrganization = async (u: ReturnType<typeof userEvent.setup>) => {
    await u.click(screen.getByRole('button', { name: /Name type/ }));
    await u.click(screen.getByRole('option', { name: 'Organization' }));
  };
  const created = { recordNumber: 10060, linkedToExisting: false, detailsProposed: [], name: { id: 'org' } };

  it('asks the type first, then the name, and passes axe', async () => {
    const u = userEvent.setup();
    const { container } = show();
    await asOrganization(u);
    const type = await screen.findByRole('button', { name: /Organization type/ });
    const name = screen.getByRole('textbox', { name: /Organization name/ });
    expect(type.compareDocumentPosition(name) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.getByRole('heading', { name: 'Premises' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Identifiers' })).toBeInTheDocument();
    // D3: the type's help says a gang is not recorded here.
    expect(type).toHaveAccessibleDescription(/criminal street gang is not recorded here/);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('holds a new organization to the type the agency requires, before sending', async () => {
    const u = userEvent.setup();
    show();
    await asOrganization(u);
    await u.type(screen.getByRole('textbox', { name: /Organization name/ }), 'Quick Stop');
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    expect(
      await screen.findByRole('link', { name: /Organization type: This agency requires an organization’s type\./ }),
    ).toBeInTheDocument();
    expect(createName).not.toHaveBeenCalled();
  });

  it('asks for premises and a phone only where the agency requires them', async () => {
    settings.organizationRequiredFields = ['Premises', 'Phone'];
    const u = userEvent.setup();
    show();
    await asOrganization(u);
    await u.type(screen.getByRole('textbox', { name: /Organization name/ }), 'Quick Stop');
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    expect(await screen.findByRole('link', { name: /Premises: This agency requires/ })).toBeInTheDocument();
    // This role cannot read locations, so the picker is only its label, marked required all the same.
    expect(within(screen.getByRole('region', { name: 'Premises' })).getByText(/\(required\)/)).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: /Primary phone: This agency requires a phone number/ }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Organization type:/ })).toBeNull();
    expect(createName).not.toHaveBeenCalled();
  });

  it('sends the type, the identifiers and the check, and offers only an organization’s identifier types', async () => {
    createName.mockResolvedValue(created);
    const u = userEvent.setup();
    show();
    await asOrganization(u);
    await u.click(await screen.findByRole('button', { name: /Organization type/ }));
    await u.click(screen.getByRole('option', { name: 'Financial institution' }));
    await u.type(screen.getByRole('textbox', { name: /Organization name/ }), 'Lone Star Credit Union');
    await u.click(screen.getByRole('button', { name: 'Add an identifier' }));
    await u.click(screen.getByRole('button', { name: /Identifier 1 type/ }));
    expect(screen.queryByRole('option', { name: /Operator license/ })).toBeNull();
    expect(screen.queryByRole('option', { name: /Social Security/ })).toBeNull();
    await u.click(screen.getByRole('option', { name: /Federal employer/ }));
    await u.type(screen.getByRole('textbox', { name: /Identifier 1 number/ }), '75-1234567');
    // An entry left empty is not sent.
    await u.click(screen.getByRole('button', { name: 'Add an identifier' }));
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(createName).toHaveBeenCalled());
    expect(createName.mock.calls[0]?.[0]).toMatchObject({
      nameType: 'Business',
      lastOrBusinessName: 'Lone Star Credit Union',
      organizationType: 'FinancialInstitution',
      premisesLocationId: null,
      identifiers: [{ identifierTypeId: 'fein', value: '75-1234567', issuingAuthority: null }],
      checkOrganizationFields: true,
      firstName: null,
    });
    // The search before create weighs the identifier too (D9).
    await waitFor(() =>
      expect(findMatches.mock.calls.at(-1)?.[0]).toMatchObject({
        nameType: 'Business',
        identifiers: [{ identifierTypeId: 'fein', value: '75-1234567' }],
      }),
    );
  });

  it('refuses an identifier written as a Social Security number on its own field', async () => {
    const u = userEvent.setup();
    show();
    await asOrganization(u);
    await u.click(await screen.findByRole('button', { name: /Organization type/ }));
    await u.click(screen.getByRole('option', { name: 'Business' }));
    await u.type(screen.getByRole('textbox', { name: /Organization name/ }), 'Joe’s Pawn');
    await u.click(screen.getByRole('button', { name: 'Add an identifier' }));
    await u.type(screen.getByRole('textbox', { name: /Identifier 1 number/ }), '123-45-6789');
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    expect(
      await screen.findByRole('link', { name: /Identifiers: Identifier 1 needs attention\./ }),
    ).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Identifier 1 number/ })).toHaveAccessibleDescription(
      /never an organization’s identifier/,
    );
    expect(createName).not.toHaveBeenCalled();
  });

  it('tells a role that cannot read the types why there are none, as an error only where the type is required', async () => {
    readOrganizationTypes.mockImplementation(() => Promise.reject(new ApiProblem(403, { code: 'forbidden' } as never)));
    const u = userEvent.setup();
    show();
    await asOrganization(u);
    const type = await screen.findByRole('button', { name: /Organization type/ });
    await waitFor(() => expect(type).toHaveAccessibleDescription(/Your role cannot read the organization types/));
    expect(type.closest('[data-invalid]')).not.toBeNull();
  });

  it('only describes the missing types where the agency does not require one', async () => {
    settings.organizationRequiredFields = [];
    readOrganizationTypes.mockImplementation(() => Promise.reject(new ApiProblem(403, { code: 'forbidden' } as never)));
    const u = userEvent.setup();
    show();
    await asOrganization(u);
    const type = await screen.findByRole('button', { name: /Organization type/ });
    await waitFor(() => expect(type).toHaveAccessibleDescription(/Your role cannot read the organization types/));
    expect(type.closest('[data-invalid]')).toBeNull();
  });

  it('puts the server’s required-field refusal on the type', async () => {
    settings.organizationRequiredFields = [];
    createName.mockRejectedValueOnce(
      new ApiProblem(400, {
        code: 'validation',
        errors: { OrganizationType: ['This agency requires an organization’s type.'] },
      } as never),
    );
    const u = userEvent.setup();
    show();
    await asOrganization(u);
    await u.type(screen.getByRole('textbox', { name: /Organization name/ }), 'Quick Stop');
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    expect(await screen.findByRole('button', { name: /Organization type/ })).toHaveAccessibleDescription(
      /This agency requires an organization’s type\./,
    );
  });

  it('sends a person with no organization parts', async () => {
    createName.mockResolvedValue(created);
    const u = userEvent.setup();
    show({ last: 'Carter' });
    await u.click(screen.getByRole('button', { name: /Create name/ }));
    await waitFor(() => expect(createName).toHaveBeenCalled());
    expect(createName.mock.calls[0]?.[0]).toMatchObject({
      nameType: 'Person',
      organizationType: null,
      premisesLocationId: null,
      identifiers: null,
    });
  });
});
