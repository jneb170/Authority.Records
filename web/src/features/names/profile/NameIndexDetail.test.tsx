// The name index detail mounted with a profile as a fixture: the router, the session and the API are replaced, so this
// checks what the section shows and sends (classic retirement B8a).
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { Name } from '../api';
import type { NameProfile } from './profileApi';

const user = { userId: 'me', permissions: ['name.read', 'name.write', 'records.read', 'location.read'] };
const navigate = vi.fn(() => Promise.resolve());
const saveProfileItem = vi.fn();
const removeProfileItem = vi.fn();
const recordDescriptors = vi.fn();
let profile: NameProfile;

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: { recordNumber?: string } }) => (
    <a href={`/app${to.replace('$recordNumber', params?.recordNumber ?? '')}`}>{children}</a>
  ),
  useNavigate: () => navigate,
}));
vi.mock('../../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../api', async (original) => ({
  ...(await original<typeof import('../api')>()),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () =>
      Promise.resolve(
        type === 'NameIdentifierType'
          ? [
              { id: 'sid', value: 'SID', label: 'State ID (SID)' },
              { id: 'soc', value: 'SOC', label: 'Social Security Number' },
              { id: 'fein', value: 'FEIN', label: 'Federal employer identification number' },
              { id: 'own', value: 'MEMBER', label: 'Membership number' },
            ]
          : type === 'AliasType'
            ? [{ id: 'aka', value: 'AKA', label: 'Also known as' }]
            : [],
      ),
  }),
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => Promise.resolve(Object.fromEntries(ids.map((id) => [id, 'D. Reyes']))),
    enabled: ids.length > 0,
  }),
}));
vi.mock('./profileApi', async (original) => ({
  ...(await original<typeof import('./profileApi')>()),
  nameProfileQuery: (id: string) => ({
    queryKey: ['names', 'profile', id],
    queryFn: () => Promise.resolve(profile),
  }),
  saveProfileItem: (...args: unknown[]) => saveProfileItem(...args) as unknown,
  removeProfileItem: (...args: unknown[]) => removeProfileItem(...args) as unknown,
  recordDescriptors: (...args: unknown[]) => recordDescriptors(...args) as unknown,
}));

const { NameIndexDetail } = await import('./NameIndexDetail');
const { checkDescription, checkItem } = await import('./profileDialogs');

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: {},
  state: 'TX',
};
const recorded = {
  recordedAtUtc: '2026-03-01T15:00:00',
  recordedByUserId: 'u1',
  sourceOwnerType: null,
  sourceOwnerId: null,
  sourceRecordNumber: null,
  sourceNumber: null,
};
const empty: NameProfile = {
  nameId: 'n1',
  aliases: [],
  additionalDatesOfBirth: [],
  identifiers: [],
  scarsMarksTattoos: [],
  addresses: [],
  emails: [],
  employers: [],
  descriptorHistory: [],
  organizations: [],
};
const person = { id: 'n1', recordNumber: 10000, nameType: 'Person', lastOrBusinessName: 'Carter' } as unknown as Name;
const business = { ...person, nameType: 'Business', lastOrBusinessName: 'Walgreen Co.' } as Name;

function show(name: Name, editing: boolean, onDescriptionRecorded = vi.fn(() => Promise.resolve())) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <NameIndexDetail
        name={name}
        editing={editing}
        canWrite
        settings={settings as never}
        today="2026-06-01"
        onActivity={() => undefined}
        onDescriptionRecorded={onDescriptionRecorded}
      />
    </QueryClientProvider>,
  );
  return { ...view, client, onDescriptionRecorded };
}

beforeEach(() => {
  profile = empty;
  saveProfileItem.mockReset();
  removeProfileItem.mockReset();
  recordDescriptors.mockReset();
});

describe('NameIndexDetail', () => {
  it('shows each entry with who recorded it and the report it came from', async () => {
    profile = {
      ...empty,
      aliases: [
        {
          id: 'a1',
          aliasTypeId: 'aka',
          aliasTypeLabel: 'Also known as',
          lastOrBusinessName: 'Smith',
          firstName: 'Johnny',
          middleName: null,
          provenance: { ...recorded, sourceOwnerType: 'Incident', sourceRecordNumber: 10002, sourceNumber: '26-0002' },
        },
      ],
      addresses: [
        {
          id: 'd1',
          locationId: 'l1',
          locationRecordNumber: 20001,
          addressText: '100 Main St',
          addressTypeId: null,
          addressTypeLabel: null,
          fromDate: '2024-01-02T00:00:00',
          toDate: null,
          provenance: recorded,
        },
        {
          id: 'd2',
          locationId: 'l2',
          locationRecordNumber: null,
          addressText: null,
          addressTypeId: null,
          addressTypeLabel: null,
          fromDate: null,
          toDate: null,
          provenance: recorded,
        },
      ],
    };
    const { container } = show(person, false);
    const aliases = await screen.findByRole('region', { name: /Aliases and other names/ });
    expect(within(aliases).getByText('Smith, Johnny')).toBeInTheDocument();
    expect(await within(aliases).findByText(/by D\. Reyes/)).toBeInTheDocument();
    expect(within(aliases).getByRole('link', { name: 'incident 26-0002' })).toHaveAttribute(
      'href',
      '/app/incidents/by-number/10002',
    );
    const addresses = screen.getByRole('region', { name: /Address history/ });
    expect(within(addresses).getByRole('link', { name: '100 Main St' })).toHaveAttribute(
      'href',
      '/app/locations/by-number/20001',
    );
    expect(within(addresses).getAllByText('Current')).toHaveLength(2);
    // A location the role cannot read is withheld by the server: said, never blank.
    expect(within(addresses).getByText('An address your role cannot read')).toBeInTheDocument();
    // Read only: nothing offered but the hint.
    expect(screen.queryByRole('button', { name: /^Add/ })).toBeNull();
    expect(screen.getByText('Press Modify to add, correct or remove these details.')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows a business only the kinds a business has', async () => {
    show(business, true);
    expect(await screen.findByRole('region', { name: /Names over time/ })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: /Other identifiers/ })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: /Premises and other addresses/ })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: /Contact for organizations/ })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: /E-mail addresses/ })).toBeInTheDocument();
    for (const personOnly of [/Other dates of birth/, /Scars, marks/, /Employment/, /Description history/])
      expect(screen.queryByRole('region', { name: personOnly })).toBeNull();
  });

  it('adds an alias while editing and shows the profile the server answers', async () => {
    const alias = {
      id: 'a9',
      aliasTypeId: null,
      aliasTypeLabel: null,
      lastOrBusinessName: 'Carter-Smith',
      firstName: 'Marc',
      middleName: null,
      provenance: recorded,
    };
    saveProfileItem.mockResolvedValue({ itemId: 'a9', profile: { ...empty, aliases: [alias] } });
    const u = userEvent.setup();
    show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Add alias' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add an alias' });
    // Required, checked before sending.
    await u.click(within(dialog).getByRole('button', { name: 'Add alias' }));
    expect(within(dialog).getByText('Enter the name.')).toBeInTheDocument();
    expect(saveProfileItem).not.toHaveBeenCalled();
    await u.type(within(dialog).getByRole('textbox', { name: /Last name/ }), 'Carter-Smith');
    await u.type(within(dialog).getByRole('textbox', { name: 'First name' }), 'Marc');
    await u.click(within(dialog).getByRole('button', { name: 'Add alias' }));
    await waitFor(() => expect(saveProfileItem).toHaveBeenCalledTimes(1));
    expect(saveProfileItem).toHaveBeenCalledWith('n1', 'aliases', undefined, {
      aliasTypeId: null,
      lastOrBusinessName: 'Carter-Smith',
      firstName: 'Marc',
      middleName: null,
    });
    expect(await screen.findByText('Alias added.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByText('Carter-Smith, Marc')).toBeInTheDocument();
  });

  it('puts the server’s validation errors on their fields', async () => {
    saveProfileItem.mockRejectedValue(
      new ApiProblem(400, { code: 'validation', errors: { Address: ['Enter a valid email address.'] } } as never),
    );
    const u = userEvent.setup();
    show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Add e-mail address' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add an e-mail address' });
    await u.type(within(dialog).getByRole('textbox', { name: /E-mail address/ }), 'not-an-address');
    await u.click(within(dialog).getByRole('button', { name: 'Add e-mail address' }));
    expect(await within(dialog).findByText('Enter a valid email address.')).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /E-mail address/ })).toHaveFocus());
    expect(within(dialog).getByRole('textbox', { name: /E-mail address/ })).toHaveAttribute('aria-invalid', 'true');
  });

  it('reviews a possible duplicate identifier and sends the review with Save anyway', async () => {
    const candidate = {
      nameId: '22222222-2222-4222-8222-222222222222',
      recordNumber: 10001,
      nameType: 'Person',
      lastOrBusinessName: 'Cartwright',
      firstName: 'Marcus',
      dateOfBirth: null,
      score: 60,
      strength: 3,
      hasConflicts: false,
      evidence: [],
    };
    saveProfileItem
      .mockRejectedValueOnce(
        new ApiProblem(409, { code: 'name.possible-duplicate', matches: [{ candidate, action: 1 }] } as never),
      )
      .mockResolvedValueOnce({ itemId: 'i1', profile: empty });
    const u = userEvent.setup();
    show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Add identifier' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add an identifier' });
    await u.click(within(dialog).getByRole('button', { name: /Type/ }));
    await u.click(await screen.findByRole('option', { name: 'State ID (SID)' }));
    await u.type(within(dialog).getByRole('textbox', { name: /Number/ }), 'TX1234567');
    await u.click(within(dialog).getByRole('button', { name: 'Add identifier' }));
    expect(await within(dialog).findByRole('heading', { name: /Possible duplicate/ })).toBeInTheDocument();
    await u.click(within(dialog).getByText(/I have checked these records/));
    await u.click(within(dialog).getByRole('button', { name: 'Save anyway' }));
    await waitFor(() => expect(saveProfileItem).toHaveBeenCalledTimes(2));
    expect(saveProfileItem.mock.calls[1]?.[3]).toMatchObject({
      identifierTypeId: 'sid',
      value: 'TX1234567',
      reviewedMatchNameIds: [candidate.nameId],
    });
    expect(await screen.findByText('Identifier added.')).toBeInTheDocument();
  });

  it('reviews an organization’s premises that match another organization and sends the review with Save anyway', async () => {
    const candidate = {
      nameId: '33333333-3333-4333-8333-333333333333',
      recordNumber: 10002,
      nameType: 'Business',
      lastOrBusinessName: 'Walgreens',
      firstName: null,
      dateOfBirth: null,
      score: 60,
      strength: 3,
      hasConflicts: false,
      evidence: [],
    };
    profile = {
      ...empty,
      addresses: [
        {
          id: 'd1',
          locationId: 'l1',
          locationRecordNumber: 20001,
          addressText: '100 Main St',
          addressTypeId: null,
          addressTypeLabel: null,
          fromDate: null,
          toDate: null,
          provenance: recorded,
        },
      ],
    };
    saveProfileItem
      .mockRejectedValueOnce(
        new ApiProblem(409, { code: 'name.possible-duplicate', matches: [{ candidate, action: 1 }] } as never),
      )
      .mockResolvedValueOnce({ itemId: 'd1', profile });
    const u = userEvent.setup();
    show(business, true);
    await u.click(await screen.findByRole('button', { name: 'Correct address 100 Main St' }));
    const dialog = await screen.findByRole('dialog', { name: 'Correct the address' });
    await u.click(within(dialog).getByRole('button', { name: 'Save correction' }));
    expect(await within(dialog).findByRole('heading', { name: /Possible duplicate/ })).toBeInTheDocument();
    await u.click(within(dialog).getByText(/I have checked these records/));
    await u.click(within(dialog).getByRole('button', { name: 'Save anyway' }));
    await waitFor(() => expect(saveProfileItem).toHaveBeenCalledTimes(2));
    expect(saveProfileItem.mock.calls[1]?.[3]).toMatchObject({
      locationId: 'l1',
      reviewedMatchNameIds: [candidate.nameId],
    });
  });

  it('drops the duplicate review once the identifier is changed', async () => {
    saveProfileItem.mockRejectedValueOnce(
      new ApiProblem(409, {
        code: 'name.possible-duplicate',
        matches: [
          {
            candidate: {
              nameId: 'x',
              recordNumber: 10001,
              nameType: 'Person',
              lastOrBusinessName: 'Cartwright',
              score: 60,
              strength: 3,
              hasConflicts: false,
              evidence: [],
            },
            action: 1,
          },
        ],
      } as never),
    );
    const u = userEvent.setup();
    show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Add identifier' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add an identifier' });
    await u.click(within(dialog).getByRole('button', { name: /Type/ }));
    await u.click(await screen.findByRole('option', { name: 'State ID (SID)' }));
    await u.type(within(dialog).getByRole('textbox', { name: /Number/ }), 'TX1');
    await u.click(within(dialog).getByRole('button', { name: 'Add identifier' }));
    expect(await within(dialog).findByRole('heading', { name: /Possible duplicate/ })).toBeInTheDocument();
    await u.type(within(dialog).getByRole('textbox', { name: /Number/ }), '2');
    expect(within(dialog).queryByRole('heading', { name: /Possible duplicate/ })).toBeNull();
  });

  it('removes an entry after asking', async () => {
    profile = {
      ...empty,
      emails: [{ id: 'e1', address: 'mc@example.com', provenance: recorded }],
    };
    removeProfileItem.mockResolvedValue(undefined);
    const u = userEvent.setup();
    show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Remove e-mail address mc@example.com' }));
    await u.click(await screen.findByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(removeProfileItem).toHaveBeenCalledWith('n1', 'emails', 'e1'));
    expect(await screen.findByText('E-mail address mc@example.com removed.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: /E-mail addresses/ })).toHaveFocus();
  });

  it('records a description and lets the screen read the name again', async () => {
    recordDescriptors.mockResolvedValue({ entryId: 'x', profile: empty });
    const u = userEvent.setup();
    const { onDescriptionRecorded } = show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Record a description' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record a description' });
    await u.type(within(dialog).getByRole('textbox', { name: 'Height' }), '511');
    await u.click(within(dialog).getByRole('button', { name: 'Record description' }));
    await waitFor(() => expect(recordDescriptors).toHaveBeenCalledTimes(1));
    expect(recordDescriptors).toHaveBeenCalledWith('n1', {
      effectiveDate: '2026-06-01',
      heightInches: 71,
      weightLbs: null,
      hairColorId: null,
      eyeColorId: null,
      skinToneId: null,
    });
    await waitFor(() => expect(onDescriptionRecorded).toHaveBeenCalled());
    expect(await screen.findByText('Description recorded.')).toBeInTheDocument();
  });
});

describe('NameIndexDetail, the details', () => {
  it('focuses the first field a refused save marks, and names each dialog with its article', async () => {
    const u = userEvent.setup();
    show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Add scar, mark or tattoo' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a scar, mark or tattoo' });
    await u.click(within(dialog).getByRole('button', { name: 'Add scar, mark or tattoo' }));
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /Description/ })).toHaveFocus());
  });

  it('offers no new address to a role that cannot read locations, and says why', async () => {
    const saved = user.permissions;
    user.permissions = saved.filter((p) => p !== 'location.read');
    try {
      show(person, true);
      const addresses = await screen.findByRole('region', { name: /Address history/ });
      expect(within(addresses).queryByRole('button', { name: 'Add address' })).toBeNull();
      expect(within(addresses).getByText(/cannot read locations/)).toBeInTheDocument();
    } finally {
      user.permissions = saved;
    }
  });

  it('says so when the name already had the entry, or the description was already in effect', async () => {
    const existing = { id: 'e1', address: 'mc@example.com', provenance: recorded };
    profile = { ...empty, emails: [existing] };
    saveProfileItem.mockResolvedValue({ itemId: 'e1', profile });
    recordDescriptors.mockResolvedValue({ entryId: null, profile });
    const u = userEvent.setup();
    const { onDescriptionRecorded } = show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Add e-mail address' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add an e-mail address' });
    await u.type(within(dialog).getByRole('textbox', { name: /E-mail address/ }), 'MC@example.com');
    await u.click(within(dialog).getByRole('button', { name: 'Add e-mail address' }));
    expect(await screen.findByText('That e-mail address is already on the name.')).toBeInTheDocument();

    await u.click(screen.getByRole('button', { name: 'Record a description' }));
    const description = await screen.findByRole('dialog', { name: 'Record a description' });
    await u.type(within(description).getByRole('textbox', { name: 'Weight (lb)' }), '180');
    await u.click(within(description).getByRole('button', { name: 'Record description' }));
    expect(await screen.findByText(/Nothing was recorded/)).toBeInTheDocument();
    expect(onDescriptionRecorded).not.toHaveBeenCalled();
  });
});

describe('NameIndexDetail, the lock and the SSN', () => {
  it('withdraws an open dialog once the lock ends', async () => {
    const u = userEvent.setup();
    const { rerender, client } = show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Add alias' }));
    await screen.findByRole('dialog', { name: 'Add an alias' });
    rerender(
      <QueryClientProvider client={client}>
        <NameIndexDetail
          name={person}
          editing={false}
          canWrite
          settings={settings as never}
          today="2026-06-01"
          onActivity={() => undefined}
          onDescriptionRecorded={() => Promise.resolve()}
        />
      </QueryClientProvider>,
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(screen.queryByRole('button', { name: 'Add alias' })).toBeNull();
  });

  it('offers no Social Security type and refuses an SSN-shaped number before sending', async () => {
    const u = userEvent.setup();
    show(person, true);
    await u.click(await screen.findByRole('button', { name: 'Add identifier' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add an identifier' });
    await u.click(within(dialog).getByRole('button', { name: /Type/ }));
    expect(await screen.findByRole('option', { name: 'State ID (SID)' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /Social Security/ })).toBeNull();
    // An organization's type is refused on a person (roadmap 1.13, D8); the agency's own type fits either.
    expect(screen.queryByRole('option', { name: /employer identification/ })).toBeNull();
    expect(screen.getByRole('option', { name: 'Membership number' })).toBeInTheDocument();
    await u.click(screen.getByRole('option', { name: 'State ID (SID)' }));
    await u.type(within(dialog).getByRole('textbox', { name: /Number/ }), '123-45-6789');
    await u.click(within(dialog).getByRole('button', { name: 'Add identifier' }));
    expect(await within(dialog).findByText(/in the name’s SSN field/)).toBeInTheDocument();
    expect(saveProfileItem).not.toHaveBeenCalled();
  });
});

describe('an organization’s identifier types', () => {
  it('offers an organization its own types and no person type', async () => {
    const u = userEvent.setup();
    show(business, true);
    await u.click(await screen.findByRole('button', { name: 'Add identifier' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add an identifier' });
    await u.click(within(dialog).getByRole('button', { name: /Type/ }));
    expect(await screen.findByRole('option', { name: 'Federal employer identification number' })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Membership number' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'State ID (SID)' })).toBeNull();
    expect(screen.queryByRole('option', { name: /Social Security/ })).toBeNull();
  });

  it('says a person’s type held from before the rule must change, rather than send a correction the server refuses', async () => {
    profile = {
      ...empty,
      identifiers: [
        {
          id: 'i1',
          identifierTypeId: 'sid',
          identifierTypeCode: 'SID',
          identifierTypeLabel: 'State ID (SID)',
          value: 'TX12345678',
          issuingAuthority: 'TX',
          provenance: recorded,
        },
      ],
    } as NameProfile;
    const u = userEvent.setup();
    show(business, true);
    await u.click(await screen.findByRole('button', { name: 'Correct State ID (SID) TX12345678' }));
    const dialog = await screen.findByRole('dialog', { name: 'Correct the identifier' });
    await u.click(within(dialog).getByRole('button', { name: 'Save correction' }));
    expect(await within(dialog).findByText(/That type is a person’s/)).toBeInTheDocument();
    expect(saveProfileItem).not.toHaveBeenCalled();
  });
});

describe('checks before sending', () => {
  it('needs a part of the description, within the server’s ranges, and no date after today', () => {
    expect(checkDescription({ effectiveDate: '2026-06-01' }, '2026-06-01').found.description).toBeDefined();
    expect(checkDescription({ effectiveDate: '2026-06-02', weightLbs: '180' }, '2026-06-01').found.effectiveDate).toBe(
      'A description cannot take effect after today.',
    );
    expect(checkDescription({ effectiveDate: '2026-06-01', height: "11'" }, '2026-06-01').found.height).toBe(
      'Height must be from 1 inch to 10 feet.',
    );
    expect(checkDescription({ effectiveDate: '2026-06-01', height: '5.10' }, '2026-06-01').found.height).toBe(
      'Type a height such as 510, 5-10, 5\'10" or 70 (inches).',
    );
    expect(checkDescription({ effectiveDate: '2026-06-01', weightLbs: 'heavy' }, '2026-06-01').found.weightLbs).toBe(
      'Enter a whole number.',
    );
    expect(checkDescription({ effectiveDate: '2026-06-01', height: '70' }, '2026-06-01').body?.heightInches).toBe(70);
    expect(checkDescription({ effectiveDate: '2026-06-01', height: '5-10' }, '2026-06-01').body?.heightInches).toBe(70);
  });

  it('keeps an end date after its start and both no later than today', () => {
    expect(
      checkItem('addresses', { locationId: 'l', fromDate: '2025-01-02', toDate: '2025-01-01' }, '2026-06-01'),
    ).toEqual({ toDate: 'The end date cannot be before the start date.' });
    expect(checkItem('employers', { employerName: 'X', fromDate: '2026-06-02' }, '2026-06-01')).toEqual({
      fromDate: 'The start date cannot be after today.',
    });
    expect(checkItem('dates-of-birth', { dateOfBirth: '1899-12-31' }, '2026-06-01')).toEqual({
      dateOfBirth: 'A date of birth must be after 1900.',
    });
  });

  it('keeps an organization’s names over time with the dates each was used (1.13 PR 5b, D6)', async () => {
    const legal = {
      id: 'a1',
      aliasTypeId: 'aka',
      aliasTypeLabel: 'Legal name',
      lastOrBusinessName: 'Walgreen Co.',
      firstName: null,
      middleName: null,
      fromDate: '2001-05-01T00:00:00',
      toDate: null,
      provenance: recorded,
    };
    profile = { ...empty, aliases: [legal] };
    saveProfileItem.mockResolvedValue({
      itemId: 'a1',
      profile: { ...empty, aliases: [{ ...legal, toDate: null, fromDate: null }] },
    });
    const u = userEvent.setup();
    show(business, true);
    const names = await screen.findByRole('region', { name: /Names over time/ });
    expect(within(names).getByText('Legal name')).toBeInTheDocument();
    expect(within(names).getByText('Still used')).toBeInTheDocument();
    await u.click(within(names).getByRole('button', { name: 'Correct alias Walgreen Co.' }));
    const dialog = await screen.findByRole('dialog', { name: 'Correct the alias' });
    // No first or middle name for an organization; the dates it was used instead.
    expect(within(dialog).queryByRole('textbox', { name: 'First name' })).toBeNull();
    const from = within(dialog).getByLabelText('Used from');
    expect(from).toHaveValue('2001-05-01');
    await u.type(within(dialog).getByLabelText(/Used until/), '2001-04-01');
    await u.click(within(dialog).getByRole('button', { name: 'Save correction' }));
    expect(within(dialog).getByText('The end date cannot be before the start date.')).toBeInTheDocument();
    expect(saveProfileItem).not.toHaveBeenCalled();
    // Emptied, both are sent as null, which clears them (a body with neither would keep them).
    await u.clear(from);
    await u.clear(within(dialog).getByLabelText(/Used until/));
    await u.click(within(dialog).getByRole('button', { name: 'Save correction' }));
    await waitFor(() => expect(saveProfileItem).toHaveBeenCalledTimes(1));
    expect(saveProfileItem).toHaveBeenCalledWith('n1', 'aliases', 'a1', {
      aliasTypeId: 'aka',
      lastOrBusinessName: 'Walgreen Co.',
      firstName: null,
      middleName: null,
      fromDate: null,
      toDate: null,
    });
  });

  it('lists the organizations the name is a contact for, with the review due (1.13 PR 5b, D15)', async () => {
    profile = {
      ...empty,
      organizations: [
        {
          id: 'c1',
          organizationNameId: 'o1',
          organizationName: 'Walgreens #4412',
          organizationRecordNumber: 30001,
          organizationType: 'Business',
          organizationClosedOn: null,
          role: 'KeyHolder',
          roleLabel: 'Key holder',
          isCurrent: true,
          fromDate: '2025-01-01T00:00:00',
          toDate: null,
          phone: '972-555-0100',
          reviewedOn: null,
          dueForReviewSince: '2026-02-01T00:00:00',
          provenance: { ...recorded, recordedByUserId: null },
        },
      ],
    };
    const { container } = show(person, true);
    const section = await screen.findByRole('region', { name: /Contact for organizations/ });
    expect(within(section).getByRole('link', { name: 'Walgreens #4412' })).toHaveAttribute(
      'href',
      '/app/names/$nameId',
    );
    expect(within(section).getByText('Key holder')).toBeInTheDocument();
    expect(within(section).getByText(/Due for review since/)).toBeInTheDocument();
    expect(within(section).getByText('Never reviewed')).toBeInTheDocument();
    expect(within(section).getByText('972-555-0100')).toBeInTheDocument();
    // Changed on the organization's page, never here.
    expect(within(section).queryByRole('button')).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });
});
