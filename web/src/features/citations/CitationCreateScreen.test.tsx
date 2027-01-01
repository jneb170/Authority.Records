// The new-citation screen with the router, the session and the API replaced: one POST with what was entered, the court
// asked for first where the agency requires it, a role that may create but not read told so, and an incident the create
// would refuse never preselected.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { dateTimeValue, setDateTime } from '../../test/dateTime';
import { recentForm, recentRecord } from '../../test/recentFields';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  state: 'TX',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
};
let user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read', 'incident.read'] };
const navigate = vi.fn<(nav: Record<string, unknown>) => void>();
const posted: unknown[] = [];
let postAnswer: unknown;
let courtRequired = false;
let fromIncident: unknown;

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, search }: { children: ReactNode; search?: object }) => (
    <a href="/app/x" data-search={JSON.stringify(search)}>
      {children}
    </a>
  ),
  useBlocker: () => ({ status: 'idle' }),
  useNavigate: () => navigate,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../arrests/api', async (original) => ({
  ...(await original<typeof import('../arrests/api')>()),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () => Promise.resolve(type === 'Court' ? [{ id: 'court1', label: 'Municipal Court' }] : []),
  }),
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  picklistSettingQuery: (type: string) => ({
    queryKey: ['setting', type, courtRequired],
    queryFn: () => Promise.resolve({ picklistType: type, isRequired: courtRequired }),
  }),
  fromIncidentQuery: (iid: string) => ({
    queryKey: ['incidents', 'detail', iid],
    queryFn: () => Promise.resolve(fromIncident),
  }),
}));
let scanAnswer: unknown;
/** Holds the next card read until the test lets it go. */
let holdScan: ((answer: unknown) => void) | 'next' | undefined;
let matchesAnswer: unknown[] = [];
let createAnswer: unknown;
const matched: unknown[] = [];
const createdNames: unknown[] = [];
const addresses: unknown[] = [];
vi.mock('../names/api', async (original) => ({
  ...(await original<typeof import('../names/api')>()),
  readLicenceScan: () =>
    holdScan === 'next' ? new Promise((resolve) => (holdScan = resolve)) : Promise.resolve(scanAnswer),
  addLicenceAddress: (...args: unknown[]) => {
    addresses.push(args);
    return Promise.resolve({});
  },
}));
vi.mock('../../api/names', () => ({
  findMatches: (body: unknown) => {
    matched.push(body);
    return Promise.resolve(matchesAnswer);
  },
  createName: (body: unknown) => {
    createdNames.push(body);
    return Promise.resolve(createAnswer);
  },
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  postCitation: (body: unknown) => {
    posted.push(body);
    return postAnswer instanceof Error ? Promise.reject(postAnswer) : Promise.resolve(postAnswer);
  },
}));

const { CitationCreateScreen } = await import('./CitationCreateScreen');
const { courtDraftWarning } = await import('./citationForm');

let recent: ReturnType<typeof recentForm>;
function mount(incidentId?: string) {
  recent = recentForm();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      {recent.around(<CitationCreateScreen incidentId={incidentId} />)}
    </QueryClientProvider>,
  );
}

const create = () => userEvent.click(screen.getByRole('button', { name: /^Create the citation/ }));

describe('a new citation', () => {
  beforeEach(() => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read', 'incident.read'] };
    navigate.mockClear();
    posted.length = 0;
    postAnswer = { id: 'cccc0000-0000-4000-8000-000000000009', recordNumber: 40009 };
    courtRequired = false;
    fromIncident = undefined;
  });

  it('creates it in one press and opens it, saying it was created', async () => {
    const { container } = mount();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), 'Speeding');
    expect((await axe(container)).violations).toEqual([]);
    await create();
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({
      description: 'Speeding',
      issueTimeUnknown: false,
      entryTimeZoneId: 'America/Chicago',
      citationNum: null,
      defendantNameId: null,
      courtId: null,
      incidentRecordNumbers: [],
      chargeIds: [],
    });
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    const nav = navigate.mock.calls[0]?.[0] as { to: string; params: unknown; state: (p: object) => object };
    expect(nav).toMatchObject({
      to: '/citations/$citationId',
      params: { citationId: 'cccc0000-0000-4000-8000-000000000009' },
    });
    expect(nav.state({})).toEqual({ citationCreated: 40009 });
  });

  it('asks before creating without what was typed in the charge box', async () => {
    user = { ...user, permissions: [...user.permissions, 'charge.read'] };
    mount();
    await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'x');
    await create();
    const asked = await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' });
    expect(asked).toHaveTextContent('“Add a charge”');
    expect(posted).toHaveLength(0);
    await userEvent.click(screen.getByRole('button', { name: 'Create without it' }));
    await waitFor(() => expect(posted).toHaveLength(1));
  });

  it('starts the next citation with an empty charge box, after one created without what was typed', async () => {
    user = { ...user, permissions: [...user.permissions, 'charge.read'] };
    mount();
    await userEvent.type(screen.getByRole('combobox', { name: 'Add a charge' }), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Create and start another' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Create without it' }));
    await waitFor(() => expect(posted).toHaveLength(1));
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Add a charge' })).toHaveValue(''));
  });

  it('warns, without blocking, where the agency requires a court: issuing asks for it (usability item 7)', async () => {
    courtRequired = true;
    mount();
    await screen.findByText(courtDraftWarning);
    await create();
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({ courtId: null });
    expect(screen.queryByText('Court is required.')).toBeNull();
  });

  it('asks for a defendant, before anything is sent, from a role that can search and create names', async () => {
    user = { ...user, permissions: [...user.permissions, 'name.read', 'name.write'] };
    mount();
    await create();
    expect((await screen.findAllByText('Choose the defendant.')).length).toBeGreaterThan(0);
    expect(posted).toHaveLength(0);
  });

  it('does not ask a role that can search names but not create them, which the server allows', async () => {
    user = { ...user, permissions: [...user.permissions, 'name.read'] };
    mount();
    await create();
    await waitFor(() => expect(posted).toHaveLength(1));
  });

  it('does not ask a role that cannot search names for a defendant, which the server allows', async () => {
    mount();
    // Never the classic page, which went in classic retirement B6b.
    expect(screen.getByText(/Your role cannot search names/)).toHaveTextContent(
      'Your role cannot search names: record the defendant’s details on the citation after it is created. Linking a name record needs a role that can search names.',
    );
    await create();
    await waitFor(() => expect(posted).toHaveLength(1));
  });

  it('refuses an issue time in the future on the agency clock', async () => {
    mount();
    setDateTime('Issue date and time', '2099-01-01T09:00');
    await create();
    expect((await screen.findAllByText('Issue time cannot be in the future.')).length).toBeGreaterThan(0);
    expect(posted).toHaveLength(0);
  });

  it('tells a role that may create but not read that the citation exists', async () => {
    user = { userId: 'me', permissions: ['citation.write', 'picklist.read'] };
    postAnswer = { recordNumber: 40010 };
    mount();
    await create();
    expect(await screen.findByText('Citation #40010 was created')).toBeInTheDocument();
    expect(screen.getByText(/Your role cannot open it/)).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
  });

  it('preselects the incident it came from, but never a voided one', async () => {
    fromIncident = {
      id: 'iiii0000-0000-4000-8000-000000000001',
      recordNumber: 10123,
      status: 'Open',
      reviewStatus: 'None',
      details: { incidentNum: '26-000123' },
    };
    const { unmount } = mount('iiii0000-0000-4000-8000-000000000001');
    const linked = await screen.findByRole('list', { name: 'Incidents the citation will be linked to' });
    expect(within(linked).getByText('26-000123')).toBeInTheDocument();
    await create();
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({ incidentRecordNumbers: [10123] });
    unmount();

    posted.length = 0;
    fromIncident = { ...(fromIncident as object), status: 'Voided' };
    mount('iiii0000-0000-4000-8000-000000000001');
    expect(await screen.findByText('Not linked to the incident you came from')).toBeInTheDocument();
    expect(screen.getByText('Not linked to an incident yet.')).toBeInTheDocument();
  });

  it('starts another with the issue date kept and the description cleared', async () => {
    mount();
    setDateTime('Issue date and time', '2026-11-20T08:15');
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), 'First one');
    await userEvent.click(screen.getByRole('button', { name: 'Create and start another' }));
    expect(await screen.findByText('Citation #40009 created.')).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
    expect(dateTimeValue('Issue date and time')).toBe('2026-11-20T08:15');
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('');
  });

  it('keeps the incident it came from when starting another, so the next citation is linked too', async () => {
    fromIncident = {
      id: 'iiii0000-0000-4000-8000-000000000001',
      recordNumber: 10123,
      status: 'Open',
      reviewStatus: 'None',
      details: { incidentNum: '26-000123' },
    };
    mount('iiii0000-0000-4000-8000-000000000001');
    await screen.findByRole('list', { name: 'Incidents the citation will be linked to' });
    await userEvent.click(screen.getByRole('button', { name: 'Create and start another' }));
    expect(await screen.findByText('Citation #40009 created.')).toBeInTheDocument();
    const linked = screen.getByRole('list', { name: 'Incidents the citation will be linked to' });
    expect(within(linked).getByText('26-000123')).toBeInTheDocument();
    await create();
    await waitFor(() => expect(posted).toHaveLength(2));
    expect(posted[1]).toMatchObject({ incidentRecordNumbers: [10123] });
  });

  it('never sends a create again when the server did not answer', async () => {
    postAnswer = new Error('Network down');
    mount();
    await create();
    expect(await screen.findByText('We could not tell whether the citation was created')).toBeInTheDocument();
    // Whatever filter the user's list starts with.
    expect(screen.getByRole('link', { name: 'Look for it in the citations list' })).toHaveAttribute(
      'data-search',
      '{"everything":true}',
    );
    expect(screen.getByRole('button', { name: /^Create the citation/ })).toBeDisabled();
    expect(posted).toHaveLength(1);
  });

  it('says the incident is not linked when the role cannot read incidents', () => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
    mount('iiii0000-0000-4000-8000-000000000001');
    expect(screen.getByText(/so this citation is not linked to the incident you came from/)).toBeInTheDocument();
  });

  it('never fills in a time of day for a past date when "Time unknown" is unticked', async () => {
    mount();
    await userEvent.click(screen.getByRole('checkbox', { name: 'Time unknown' }));
    const day = screen.getByLabelText(/Issue date and time/);
    await userEvent.clear(day);
    await userEvent.type(day, '2026-11-20');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Time unknown' }));
    expect(dateTimeValue('Issue date and time')).toBe('');
  });

  it('says so to a role that cannot create citations', () => {
    user = { userId: 'me', permissions: ['citation.read'] };
    mount();
    expect(screen.getByText('Your role cannot create citations.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Create the citation/ })).not.toBeInTheDocument();
  });

  it('takes the defendant and the location from the Recent panel, with Undo (roadmap 5.1)', async () => {
    user = { ...user, permissions: [...user.permissions, 'name.read', 'name.write', 'location.read'] };
    mount();
    expect([recent.offers('person'), recent.offers('place'), recent.offers('vehicle')]).toEqual([
      ['Defendant'],
      ['Location'],
      [],
    ]);
    await userEvent.type(screen.getByRole('combobox', { name: /^Defendant/ }), 'Di');
    recent.use(recentRecord('Name', 'name2', 'Diaz, Marco'), 'Defendant');
    // What was typed in the search goes, as after a choice there.
    expect(screen.getByRole('combobox', { name: 'Choose another defendant' })).toHaveValue('');
    // The same person again changes nothing: Undo still takes them off.
    recent.use(recentRecord('Name', 'name2', 'Diaz, Marco'), 'Defendant');
    expect(screen.getByRole('button', { name: 'Undo' })).toBeInTheDocument();
    recent.use(recentRecord('Location', 'loc-1', '100 Main St'), 'Location');
    await create();
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({ defendantNameId: 'name2', locationId: 'loc-1' });
  });

  it('takes the defendant off again with Undo, and then asks for one as before', async () => {
    user = { ...user, permissions: [...user.permissions, 'name.read', 'name.write'] };
    mount();
    recent.use(recentRecord('Name', 'name2', 'Diaz, Marco'), 'Defendant');
    recent.use(recentRecord('Name', 'name2', 'Diaz, Marco'), 'Defendant');
    expect(screen.getAllByText('Diaz, Marco is the defendant.').length).toBeGreaterThan(0);
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    await create();
    expect((await screen.findAllByText('Choose the defendant.')).length).toBeGreaterThan(0);
    expect(posted).toHaveLength(0);
  });

  it('offers no field to a role that cannot search names or places', () => {
    mount();
    expect([recent.offers('person'), recent.offers('place')]).toEqual([[], []]);
  });
});

const card = {
  success: true,
  documentType: 'DL',
  lastName: 'Sample',
  firstName: 'John',
  dateOfBirth: '1990-01-31T00:00:00',
  driversLicenseNumber: '12345678',
  driversLicenseStateId: 'tx',
  heightInches: 70,
  issueDate: '2022-04-15T00:00:00',
  address: { street1: '123 Main St', city: 'Austin', oneLine: '123 Main St, Austin' },
  fields: [
    { label: 'Last name', value: 'Sample', filled: true },
    { label: 'DL number', value: '12345678', filled: true },
  ],
  warnings: [],
};

describe('a defendant from a scanned licence', () => {
  beforeEach(() => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'name.read', 'name.write'] };
    posted.length = matched.length = createdNames.length = addresses.length = 0;
    postAnswer = { id: 'cccc0000-0000-4000-8000-000000000009', recordNumber: 40009 };
    scanAnswer = card;
    matchesAnswer = [];
    holdScan = undefined;
  });

  const press = async (name: string) => {
    const button = await screen.findByRole('button', { name });
    await waitFor(() => expect(button).toBeEnabled());
    await userEvent.click(button);
  };

  const scanCard = async () => {
    await userEvent.click(screen.getByRole('button', { name: /Scan licence/ }));
    const box = screen.getByRole('textbox', { name: /Scanned barcode/ });
    expect(box).toHaveFocus();
    await userEvent.type(box, 'card');
    await userEvent.click(screen.getByRole('button', { name: 'Read scan' }));
  };

  it('checks the index first, and chooses nobody until a person on file is pressed', async () => {
    matchesAnswer = [
      {
        nameId: 'n1',
        recordNumber: 7,
        nameType: 'Person',
        lastOrBusinessName: 'Sample',
        firstName: 'John',
        score: 100,
        strength: 3,
        evidence: [],
      },
    ];
    const { container } = mount();
    await scanCard();
    await screen.findByRole('button', { name: 'Choose Sample, John' });
    expect(matched[0]).toMatchObject({
      lastOrBusinessName: 'Sample',
      dateOfBirth: '1990-01-31',
      driversLicenseNumber: '12345678',
      driversLicenseStateId: 'tx',
    });
    expect((await axe(container)).violations).toEqual([]);
    await press('Choose Sample, John');
    expect(screen.queryByRole('textbox', { name: /Scanned barcode/ })).toBeNull();
    await create();
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({ defendantNameId: 'n1' });
    expect(createdNames).toHaveLength(0);
    expect(addresses).toHaveLength(0);
  });

  it('adds a person nobody on file matches, from the card, after the officer has seen it', async () => {
    createAnswer = { recordNumber: 8, name: { id: 'n2', lastOrBusinessName: 'Sample', firstName: 'John' } };
    mount();
    await scanCard();
    await press('Add this person…');
    const dialog = screen.getByRole('dialog', { name: 'New name' });
    expect(within(dialog).getByRole('textbox', { name: /Last name/ })).toHaveValue('Sample');
    expect(within(dialog).getByText(/Also saved from the card: DL number 12345678/)).toBeInTheDocument();
    expect(createdNames).toHaveLength(0);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Find or create the name' }));
    await waitFor(() => expect(createdNames).toHaveLength(1));
    expect(createdNames[0]).toMatchObject({ driversLicenseNumber: '12345678', heightInches: 70 });
    await waitFor(() => expect(addresses).toHaveLength(1));
    await create();
    await waitFor(() => expect(posted).toHaveLength(1));
    expect(posted[0]).toMatchObject({ defendantNameId: 'n2' });
  });

  it('leaves an existing record the agency linked to as it was', async () => {
    createAnswer = { recordNumber: 8, linkedToExisting: true, name: { id: 'n3', lastOrBusinessName: 'Sample' } };
    mount();
    await scanCard();
    await press('Add this person…');
    await userEvent.click(screen.getByRole('button', { name: 'Find or create the name' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(addresses).toHaveLength(0);
  });

  it('offers nobody from the card before while another is being read, and holds the create', async () => {
    mount();
    await scanCard();
    await screen.findByRole('button', { name: 'Add this person…' });
    holdScan = 'next';
    await userEvent.type(screen.getByRole('textbox', { name: /Scanned barcode/ }), 'card two');
    await userEvent.click(screen.getByRole('button', { name: 'Read scan' }));
    expect(screen.queryByRole('button', { name: 'Add this person…' })).toBeNull();
    expect(screen.getByRole('button', { name: /^Create the citation/ })).toBeDisabled();
    act(() => (holdScan as (answer: unknown) => void)({ ...card, lastName: 'Other' }));
    await waitFor(() => expect(matched.at(-1)).toMatchObject({ lastOrBusinessName: 'Other' }));
    await press('Add this person…');
    expect(screen.getByRole('textbox', { name: /Last name/ })).toHaveValue('Other');
  });

  it('says why a card could not be read, and searches for nobody', async () => {
    scanAnswer = { success: false, error: 'That is not a licence barcode.' };
    mount();
    await scanCard();
    expect(await screen.findByText('That is not a licence barcode.')).toBeInTheDocument();
    expect(matched).toHaveLength(0);
    expect(screen.queryByRole('button', { name: 'Add this person…' })).toBeNull();
  });

  it('is not offered to a role that cannot add names, which the server would refuse the read', () => {
    user = { ...user, permissions: ['citation.write', 'name.read'] };
    mount();
    expect(screen.queryByRole('button', { name: /Scan licence/ })).toBeNull();
  });
});
