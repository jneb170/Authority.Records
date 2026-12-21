// An organization's people mounted with the API replaced (roadmap 1.13 PR 5b): what the section shows, the contact
// dialog's roles by type, and what each change sends.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { Name } from '../api';
import type { OrganizationContactRole, OrganizationPerson } from './peopleApi';

const user = { userId: 'me', permissions: ['name.read', 'name.write', 'records.read'] };
const saveContact = vi.fn();
const removeContact = vi.fn();
const reviewContact = vi.fn();
let rows: OrganizationPerson[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, params }: { children: ReactNode; params?: { nameId?: string } }) => (
    <a href={`/app/names/${params?.nameId ?? ''}`}>{children}</a>
  ),
  useNavigate: () => vi.fn(),
}));
vi.mock('../../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../api', async (original) => ({
  ...(await original<typeof import('../api')>()),
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => Promise.resolve(Object.fromEntries(ids.map((id) => [id, 'D. Reyes']))),
    enabled: ids.length > 0,
  }),
}));
const roles: OrganizationContactRole[] = [
  { code: 'Owner', label: 'Owner', organizationTypes: ['Business', 'HealthCare'] },
  { code: 'Manager', label: 'Manager', organizationTypes: ['Business', 'HealthCare'] },
  { code: 'KeyHolder', label: 'Key holder', organizationTypes: null },
  { code: 'EmergencyContact', label: 'Emergency contact', organizationTypes: null },
];
vi.mock('./peopleApi', async (original) => ({
  ...(await original<typeof import('./peopleApi')>()),
  organizationPeopleQuery: (id: string, page: number, pageSize: number) => ({
    queryKey: ['names', 'people', id, page, pageSize],
    queryFn: () => Promise.resolve({ items: rows, totalCount: rows.length, pageNumber: page, pageSize, totalPages: 1 }),
  }),
  contactRolesQuery: { queryKey: ['organization-contact-roles'], queryFn: () => Promise.resolve(roles) },
  saveContact: (...args: unknown[]) => saveContact(...args) as unknown,
  removeContact: (...args: unknown[]) => removeContact(...args) as unknown,
  reviewContact: (...args: unknown[]) => reviewContact(...args) as unknown,
}));
// The name search and the new-name dialog have their own tests: a stand-in chooses a name.
vi.mock('../../vehicles/NamePicker', () => ({
  NamePicker: ({
    label,
    value,
    onChange,
    error,
  }: {
    label: string;
    value?: { label: string };
    onChange: (n: { id: string; label: string; recordNumber: number } | undefined) => void;
    error?: string;
  }) => (
    <div>
      {value ? <p>Chosen: {value.label}</p> : <p>{label}: none chosen</p>}
      {error && <p>{error}</p>}
      <button type="button" onClick={() => onChange({ id: 'p9', label: 'Ybarra, Marisol', recordNumber: 10009 })}>
        Choose Ybarra
      </button>
    </div>
  ),
}));
vi.mock('../../arrests/NewNameDialog', () => ({
  NewNameDialog: ({ onChosen }: { onChosen: (n: { id: string; label: string }) => void }) => (
    <div role="dialog" aria-label="New name">
      <button type="button" onClick={() => onChosen({ id: 'p10', label: 'Hutchins, Glen' })}>
        Create Hutchins
      </button>
    </div>
  ),
}));

const { OrganizationPeople } = await import('./OrganizationPeople');
const { checkContact } = await import('./ContactDialog');

const settings = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' };
const provenance = {
  recordedAtUtc: '2026-03-01T15:00:00',
  recordedByUserId: 'u1',
  sourceOwnerType: null,
  sourceOwnerId: null,
  sourceRecordNumber: null,
  sourceNumber: null,
};
const keyHolder: OrganizationPerson = {
  kind: 'Contact',
  contactItemId: 'c1',
  nameId: 'p1',
  nameType: 'Person',
  recordNumber: 10001,
  lastOrBusinessName: 'Ybarra',
  firstName: 'Marisol',
  middleName: null,
  role: 'KeyHolder',
  roleLabel: 'Key holder',
  occupation: null,
  isCurrent: true,
  fromDate: '2025-01-01T00:00:00',
  toDate: null,
  phone: '972-555-0100',
  reviewedOn: '2026-01-15T00:00:00',
  dueForReviewSince: null,
  provenance,
};
const emergency: OrganizationPerson = {
  ...keyHolder,
  contactItemId: 'c2',
  nameId: 'p2',
  recordNumber: 10002,
  lastOrBusinessName: 'Hutchins',
  firstName: 'Glen',
  role: 'EmergencyContact',
  roleLabel: 'Emergency contact',
  phone: null,
  reviewedOn: null,
  dueForReviewSince: '2025-12-01T00:00:00',
  provenance: { ...provenance, recordedByUserId: null },
};
const employee: OrganizationPerson = {
  ...keyHolder,
  kind: 'Employee',
  contactItemId: null,
  nameId: 'p3',
  recordNumber: 10003,
  lastOrBusinessName: 'Lee',
  firstName: 'Ann',
  role: null,
  roleLabel: null,
  occupation: 'Pharmacist',
  phone: null,
  reviewedOn: null,
};
const organization = {
  id: 'o1',
  recordNumber: 30001,
  nameType: 'Business',
  lastOrBusinessName: 'Walgreens #4412',
  organizationType: 'Business',
} as Name;

function show(editing: boolean, name: Name = organization) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <OrganizationPeople
        name={name}
        editing={editing}
        canWrite
        settings={settings as never}
        today="2026-06-01"
        onActivity={() => undefined}
      />
    </QueryClientProvider>,
  );
  return { ...view, client };
}

beforeEach(() => {
  rows = [keyHolder, emergency, employee];
  saveContact.mockReset();
  removeContact.mockReset();
  reviewContact.mockReset();
});

describe('OrganizationPeople', () => {
  it('lists the contacts with their review, then the employees, and offers nothing while not editing', async () => {
    const { container } = show(false);
    const contacts = await screen.findByRole('region', { name: /^Contacts/ });
    expect(within(contacts).getByRole('link', { name: 'Ybarra, Marisol' })).toHaveAttribute('href', '/app/names/p1');
    expect(within(contacts).getByText('Key holder')).toBeInTheDocument();
    expect(within(contacts).getByText('972-555-0100')).toBeInTheDocument();
    expect(within(contacts).getByText(/Reviewed /)).toBeInTheDocument();
    // Due is said in words, never hidden (D13).
    expect(within(contacts).getByText(/Due for review since/)).toBeInTheDocument();
    expect(within(contacts).getByText('The contact’s own')).toBeInTheDocument();
    expect(await within(contacts).findByText(/by D\. Reyes/)).toBeInTheDocument();
    const employees = screen.getByRole('region', { name: /^Employees/ });
    expect(within(employees).getByText('Pharmacist')).toBeInTheDocument();
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.getByText(/Press Modify to add, correct, review or remove a contact/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says so when nobody is recorded', async () => {
    rows = [];
    show(false);
    expect(await screen.findByText('No contact or employee is recorded.')).toBeInTheDocument();
  });

  it('marks a contact reviewed and removes one, while editing', async () => {
    reviewContact.mockResolvedValue(undefined);
    removeContact.mockResolvedValue(undefined);
    const u = userEvent.setup();
    const { client } = show(true);
    const invalidate = vi.spyOn(client, 'invalidateQueries');
    await u.click(await screen.findByRole('button', { name: 'Mark Hutchins, Glen reviewed as Emergency contact' }));
    await waitFor(() => expect(reviewContact).toHaveBeenCalledWith('o1', 'c2'));
    expect(await screen.findByText(/Hutchins, Glen marked reviewed today/)).toBeInTheDocument();
    // The contact's own profile ("Contact for organizations") and the premises' Organizations here read it too.
    const keys = invalidate.mock.calls.map(([filters]) => JSON.stringify(filters?.queryKey));
    expect(keys).toEqual(
      expect.arrayContaining([
        JSON.stringify(['names', 'people', 'o1']),
        JSON.stringify(['locations', 'organizations']),
        JSON.stringify(['names', 'profile']),
      ]),
    );
    // An employee row is the person's own entry: nothing to change here.
    expect(screen.queryByRole('button', { name: /Lee, Ann/ })).toBeNull();

    await u.click(screen.getByRole('button', { name: 'Remove Ybarra, Marisol as Key holder' }));
    const confirm = await screen.findByRole('alertdialog');
    await u.click(within(confirm).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(removeContact).toHaveBeenCalledWith('o1', 'c1'));
    expect(await screen.findByText(/Ybarra, Marisol removed as key holder/)).toBeInTheDocument();
  });

  it('closes the open dialogs when the record is no longer being changed (the lock was lost)', async () => {
    const u = userEvent.setup();
    const { rerender, client } = show(true);
    await u.click(await screen.findByRole('button', { name: 'Remove Ybarra, Marisol as Key holder' }));
    expect(await screen.findByRole('alertdialog')).toBeInTheDocument();
    rerender(
      <QueryClientProvider client={client}>
        <OrganizationPeople
          name={organization}
          editing={false}
          canWrite
          settings={settings as never}
          today="2026-06-01"
          onActivity={() => undefined}
        />
      </QueryClientProvider>,
    );
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(removeContact).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: /^Remove/ })).toBeNull();
  });

  it('adds a contact in a role the type allows, with a new person created in the same flow', async () => {
    saveContact.mockResolvedValue('c9');
    const u = userEvent.setup();
    // A church holds building contacts only (D12): no owner or manager is offered.
    show(true, { ...organization, organizationType: 'Religious' } as Name);
    await u.click(await screen.findByRole('button', { name: 'Add a contact' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a contact' });
    await u.click(within(dialog).getByRole('button', { name: 'Add contact' }));
    expect(within(dialog).getByText(/Choose the contact from the name index/)).toBeInTheDocument();
    expect(within(dialog).getByText('Choose the role.')).toBeInTheDocument();
    expect(saveContact).not.toHaveBeenCalled();

    await u.click(within(dialog).getByRole('button', { name: /Add a new person/ }));
    await u.click(await screen.findByRole('button', { name: 'Create Hutchins' }));
    const back = await screen.findByRole('dialog', { name: 'Add a contact' });
    expect(within(back).getByText('Chosen: Hutchins, Glen')).toBeInTheDocument();
    await u.click(within(back).getByRole('button', { name: /Role/ }));
    const options = (await screen.findAllByRole('option')).map((o) => o.textContent);
    expect(options).toEqual(['Key holder', 'Emergency contact']);
    await u.click(screen.getByRole('option', { name: 'Key holder' }));
    await u.type(within(back).getByRole('textbox', { name: /After-hours phone/ }), '972-555-0199');
    await u.click(within(back).getByRole('button', { name: 'Add contact' }));
    await waitFor(() => expect(saveContact).toHaveBeenCalledTimes(1));
    expect(saveContact).toHaveBeenCalledWith('o1', undefined, {
      contactNameId: 'p10',
      role: 'KeyHolder',
      fromDate: null,
      toDate: null,
      phone: '972-555-0199',
    });
    expect(await screen.findByText('Hutchins, Glen added as key holder.')).toBeInTheDocument();
  });

  it('corrects a contact, and puts the server’s field errors on their fields', async () => {
    saveContact.mockRejectedValueOnce(
      new ApiProblem(400, { code: 'validation', errors: { Phone: ['Enter a shorter phone number.'] } } as never),
    );
    const u = userEvent.setup();
    show(true);
    await u.click(await screen.findByRole('button', { name: 'Correct Ybarra, Marisol as Key holder' }));
    const dialog = await screen.findByRole('dialog', { name: 'Correct the contact' });
    expect(within(dialog).getByText('Chosen: Ybarra, Marisol')).toBeInTheDocument();
    expect(within(dialog).getByLabelText('Holds the role from')).toHaveValue('2025-01-01');
    await u.click(within(dialog).getByRole('button', { name: 'Save correction' }));
    await waitFor(() => expect(saveContact).toHaveBeenCalledTimes(1));
    expect(saveContact.mock.calls[0]).toEqual([
      'o1',
      'c1',
      { contactNameId: 'p1', role: 'KeyHolder', fromDate: '2025-01-01', toDate: null, phone: '972-555-0100' },
    ]);
    expect(within(dialog).getByRole('textbox', { name: /After-hours phone/ })).toHaveAccessibleDescription(
      /Enter a shorter phone number\./,
    );
  });

  it('checks the dates and the phone before sending', () => {
    const v = { role: 'KeyHolder', fromDate: '2026-02-01', toDate: '2026-01-01', phone: '' };
    expect(checkContact(v, true, '2026-06-01')).toEqual({ toDate: 'The end date cannot be before the start date.' });
    expect(checkContact({ ...v, fromDate: '2026-07-01', toDate: '' }, true, '2026-06-01')).toEqual({
      fromDate: 'The start date cannot be after today.',
    });
    expect(checkContact({ ...v, toDate: '', phone: '1'.repeat(31) }, true, '2026-06-01')).toEqual({
      phone: 'At most 30 characters.',
    });
  });
});
