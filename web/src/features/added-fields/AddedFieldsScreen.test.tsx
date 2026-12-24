// The Added fields page mounted with the API replaced: what it lists and says is not built yet, what its form sends, the field an
// administrator tries before it is saved and before it is switched on, the order by keyboard, and where a refusal lands.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { AddedField, AddedFields } from './api';

const mock = vi.hoisted(() => ({
  list: vi.fn<() => Promise<AddedFields>>(),
  create: vi.fn(),
  update: vi.fn(),
  active: vi.fn(),
  order: vi.fn(),
  remove: vi.fn(),
  check: vi.fn(),
  permissions: ['admin.config'] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'u', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  addedFieldsQuery: { queryKey: ['added-fields', 'admin'], queryFn: () => mock.list() },
  createAddedField: (...args: unknown[]) => mock.create(...args) as unknown,
  updateAddedField: (...args: unknown[]) => mock.update(...args) as unknown,
  setAddedFieldActive: (...args: unknown[]) => mock.active(...args) as unknown,
  setAddedFieldOrder: (...args: unknown[]) => mock.order(...args) as unknown,
  deleteAddedField: (...args: unknown[]) => mock.remove(...args) as unknown,
  checkAddedFieldValue: (...args: unknown[]) => mock.check(...args) as unknown,
}));

const { AddedFieldsScreen } = await import('./AddedFieldsScreen');

const field = (over: Partial<AddedField> = {}): AddedField => ({
  id: 'f1',
  recordType: 'Incident',
  name: "Reporter's IP address",
  help: 'Where an online report was sent from.',
  kind: 'IpAddress',
  aboutRole: 'ReportingParty',
  aboutRoleName: 'Reporting party',
  aboutRoleActive: true,
  locked: false,
  restricted: false,
  required: false,
  prints: true,
  isActive: true,
  edition: 4,
  ...over,
});
const second = field({
  id: 'f2',
  name: 'Portal report number',
  help: null,
  kind: 'ReferenceNumber',
  aboutRole: null,
  aboutRoleName: null,
  aboutRoleActive: false,
  isActive: false,
  edition: 1,
});

const fields = (...list: AddedField[]): AddedFields => ({
  fields: list,
  roles: [
    { code: 'Victim', name: 'Victim' },
    { code: 'ReportingParty', name: 'Reporting party' },
  ],
  maxActive: 40,
  maxFields: 200,
});

const problem = (status: number, code: string, more: object = {}) =>
  new ApiProblem(status, { status, code, title: 'Refused', ...more });

function showWithClient() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const shown = render(
    <QueryClientProvider client={client}>
      <AddedFieldsScreen />
    </QueryClientProvider>,
  );
  return { ...shown, client };
}
const show = () => showWithClient();

/** Opens a select and takes an option, by keyboard. */
async function choose(user: ReturnType<typeof userEvent.setup>, label: RegExp, option: string) {
  within(screen.getByRole('dialog')).getByRole('button', { name: label }).focus();
  await user.keyboard('{Enter}');
  await user.click(await screen.findByRole('option', { name: option }));
}

const dialog = () => screen.getByRole('dialog');
const answer = (question: string, choice: string) =>
  within(within(dialog()).getByRole('radiogroup', { name: question })).getByRole('radio', { name: choice });

beforeEach(() => {
  mock.permissions = ['admin.config'];
  mock.list.mockReset().mockResolvedValue(fields(field(), second));
  mock.create.mockReset().mockResolvedValue(field({ id: 'f3', name: 'New one', isActive: false }));
  mock.update.mockReset().mockResolvedValue(field());
  mock.active.mockReset().mockResolvedValue(field());
  mock.order.mockReset().mockResolvedValue(fields(second, field()));
  mock.remove.mockReset().mockResolvedValue(undefined);
  mock.check.mockReset().mockResolvedValue({ stored: '203.0.113.5', problem: null });
});

describe('the Added fields page', () => {
  it('lists the fields in their order with what each is, says what is not built yet, and passes axe', async () => {
    const { container } = show();
    const [first, other] = within(await screen.findByRole('list', { name: 'Added fields' })).getAllByRole(
      'listitem',
    ) as [HTMLElement, HTMLElement];
    expect(first).toHaveTextContent("Reporter's IP addressOn");
    expect(first).toHaveTextContent('IP address · About: Reporting party');
    expect(other).toHaveTextContent('Portal report numberOff');
    expect(other).toHaveTextContent('Reference number · About the event');
    expect(screen.getByText("Officers can't fill these in yet")).toBeInTheDocument();
    expect(screen.getByText(/never goes into a state or FBI report/)).toBeInTheDocument();
    expect(screen.getByText(/left out of a public copy until a records clerk includes it/)).toBeInTheDocument();
    expect(screen.getByText(/1 of 2 switched on; an agency can have up to 40 on and 200 in all/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('gives an example an agency knows where there is none yet', async () => {
    mock.list.mockResolvedValue(fields());
    show();
    expect(await screen.findByText(/Reporter’s IP address/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Change the order' })).toBeNull();
  });

  it('says so where the agency cannot add fields yet, and offers nothing', async () => {
    mock.list.mockRejectedValue(problem(404, 'added-fields.unavailable'));
    show();
    expect(await screen.findByText('Not available for this agency yet')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a field' })).toBeNull();
  });

  it('asks nothing of the server for somebody who may not manage them', () => {
    mock.permissions = [];
    show();
    expect(screen.getByText('Your role cannot manage added fields.')).toBeInTheDocument();
    expect(mock.list).not.toHaveBeenCalled();
  });
});

describe('adding and changing a field', () => {
  it('sends each answer, and shows the field before it is saved', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a field' }));
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveFocus();
    expect(dialog()).toHaveTextContent('Choose the kind of answer to see the field.');

    await user.type(within(dialog()).getByLabelText(/^Name/), 'Sent from');
    await user.type(within(dialog()).getByLabelText(/^Line of help/), 'An internet address.');
    await choose(user, /What kind of answer/, 'IP address');
    await choose(user, /Who is it about/, 'Reporting party');
    await user.click(answer('Who can change it?', 'Only people allowed to change locked fields'));
    await user.click(answer('Print it on the report?', 'No'));

    const sample = within(dialog()).getByRole('group', { name: 'Sample incident' });
    expect(within(sample).getByRole('textbox', { name: 'Sent from' })).toHaveAccessibleDescription(
      'An internet address.',
    );
    expect(sample).toHaveTextContent('Sample, Person');
    expect(sample).toHaveTextContent('not a real person');
    expect(dialog()).toHaveTextContent('It does not print on the report.');
    expect(dialog()).toHaveTextContent('Reports will not show a locked or restricted field until a later release');
    expect((await axe(dialog())).violations).toEqual([]);

    await user.click(within(dialog()).getByRole('button', { name: 'Save, switched off' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(mock.create).toHaveBeenCalledWith({
      recordType: 'Incident',
      name: 'Sent from',
      help: 'An internet address.',
      kind: 'IpAddress',
      aboutRole: 'ReportingParty',
      locked: true,
      restricted: false,
      required: false,
      prints: false,
      confirmBuiltInName: false,
      edition: null,
    });
    expect(
      await screen.findByText('“New one” is saved, switched off. Preview it, then switch it on.'),
    ).toBeInTheDocument();
  });

  it('takes "must be filled in" back when not everybody can change or see the field', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a field' }));
    await user.click(answer('Must it be filled in?', 'Yes, on reports started from now on'));
    await user.click(answer('Who can see it?', 'Only people allowed to see restricted fields'));
    expect(answer('Must it be filled in?', 'No')).toBeChecked();
    expect(within(dialog()).getByRole('radiogroup', { name: 'Must it be filled in?' })).toHaveAttribute(
      'aria-readonly',
      'true',
    );
    expect(dialog()).toHaveTextContent("A field that not everybody can change or see can't be required");
  });

  it.each([
    ['IP address', (sample: HTMLElement) => within(sample).getByRole('textbox')],
    ['Yes or no', (sample: HTMLElement) => within(sample).getByRole('radio', { name: 'Yes' })],
  ])('saves nothing on Enter in the preview of the kind %s', async (kind, control) => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a field' }));
    await user.type(within(dialog()).getByLabelText(/^Name/), 'Sent from');
    await choose(user, /What kind of answer/, kind);
    const box = control(within(dialog()).getByRole('group', { name: 'Sample incident' }));
    await user.click(box);
    await user.keyboard('{Enter}');
    expect(dialog()).toBeInTheDocument();
    expect(mock.create).not.toHaveBeenCalled();
    // The one button that does.
    await user.click(within(dialog()).getByRole('button', { name: 'Save, switched off' }));
    await waitFor(() => expect(mock.create).toHaveBeenCalledTimes(1));
  });

  it('says what is missing without asking the server, and puts the server’s refusal on its field', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a field' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Save, switched off' }));
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveAccessibleDescription(/Give the field a name/);
    expect(dialog()).toHaveTextContent('Choose what kind of answer the field takes.');
    expect(mock.create).not.toHaveBeenCalled();

    mock.create.mockRejectedValue(
      problem(400, 'validation', { errors: { Name: ['The agency has a field of this name already.'] } }),
    );
    await user.type(within(dialog()).getByLabelText(/^Name/), 'Portal report number');
    await choose(user, /What kind of answer/, 'Number');
    await user.click(within(dialog()).getByRole('button', { name: 'Save, switched off' }));
    await waitFor(() =>
      expect(within(dialog()).getByLabelText(/^Name/)).toHaveAccessibleDescription(/has a field of this name already/),
    );
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveFocus();
  });

  it('points to the field the report has, and adds one beside it only when told to', async () => {
    const user = userEvent.setup();
    const detail = 'Every incident report already has "Incident number", under Report numbers.';
    mock.create.mockRejectedValueOnce(problem(422, 'added-field.built-in-name', { detail }));
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a field' }));
    await user.type(within(dialog()).getByLabelText(/^Name/), 'Case number');
    await choose(user, /What kind of answer/, 'Reference number');
    await user.click(within(dialog()).getByRole('button', { name: 'Save, switched off' }));

    const question = await screen.findByRole('alertdialog', { name: 'The report already has this field' });
    expect(question).toHaveTextContent(detail);
    await user.click(within(question).getByRole('button', { name: 'Add mine as well' }));
    await waitFor(() => expect(mock.create).toHaveBeenCalledTimes(2));
    expect(mock.create.mock.calls[1]?.[0]).toMatchObject({ name: 'Case number', confirmBuiltInName: true });
  });

  it('changes a field from the edition it was opened at, and keeps what was typed when that has moved on', async () => {
    const user = userEvent.setup();
    mock.update.mockRejectedValue(problem(409, 'concurrency'));
    show();
    await user.click(await screen.findByRole('button', { name: "Change Reporter's IP address" }));
    // Somebody else saves it while the dialog is open.
    mock.list.mockResolvedValue(fields(field({ edition: 5, restricted: true }), second));
    const help = within(dialog()).getByLabelText(/^Line of help/);
    await user.clear(help);
    await user.type(help, 'Mine');
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Not saved: this field has changed since you opened it')).toBeInTheDocument();
    expect(help).toHaveValue('Mine');
    expect(mock.update).toHaveBeenCalledWith(
      'f1',
      expect.objectContaining({ edition: 4, aboutRole: 'ReportingParty' }),
    );
    // Pressed again it is still the copy they opened: it must not write over what they have not seen.
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenCalledTimes(2));
    expect(mock.update.mock.calls[1]?.[1]).toMatchObject({ edition: 4 });
  });

  it('keeps what was typed when somebody deleted the field meanwhile, and says so', async () => {
    const user = userEvent.setup();
    mock.update.mockRejectedValue(problem(404, 'not-found'));
    show();
    await user.click(await screen.findByRole('button', { name: "Change Reporter's IP address" }));
    mock.list.mockResolvedValue(fields(second));
    const help = within(dialog()).getByLabelText(/^Line of help/);
    await user.clear(help);
    await user.type(help, 'Mine');
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Not saved: this field is no longer there')).toBeInTheDocument();
    // The list behind the dialog has been read again, without the field.
    await waitFor(() => expect(document.querySelector('[data-preview="f1"]')).toBeNull());
    expect(help).toHaveValue('Mine');
    expect(screen.getByRole('dialog', { name: "Change “Reporter's IP address”" })).toBeInTheDocument();

    // The button that opened it is gone: the keyboard goes to the list's heading.
    await user.click(within(dialog()).getByRole('button', { name: 'Cancel' }));
    await user.click(await screen.findByRole('button', { name: 'Discard' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'On incident reports' })).toHaveFocus());
  });

  it('asks before it closes over what was typed', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Add a field' }));
    await user.type(within(dialog()).getByLabelText(/^Name/), 'Half');
    await user.click(within(dialog()).getByRole('button', { name: 'Cancel' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Keep typing' }));
    expect(within(dialog()).getByLabelText(/^Name/)).toHaveValue('Half');
  });

  it('keeps a role that was switched off since', async () => {
    const user = userEvent.setup();
    mock.list.mockResolvedValue(
      fields(field({ aboutRole: 'Caller', aboutRoleName: 'Caller', aboutRoleActive: false })),
    );
    show();
    expect(await screen.findByText('IP address · About: Caller (role switched off)')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: "Change Reporter's IP address" }));
    expect(within(dialog()).getByRole('button', { name: /Who is it about/ })).toHaveTextContent(
      'Caller (switched off)',
    );
    await user.click(within(dialog()).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenCalledWith('f1', expect.objectContaining({ aboutRole: 'Caller' })),
    );
  });
});

describe('the preview', () => {
  const preview = async (user: ReturnType<typeof userEvent.setup>, over: Partial<AddedField>) => {
    mock.list.mockResolvedValue(fields(field({ isActive: false, ...over })));
    show();
    await user.click(await screen.findByRole('button', { name: "Preview and switch on Reporter's IP address" }));
    return within(dialog()).getByRole('group', { name: 'Sample incident' });
  };

  it('checks what is typed as a report would, says what is wrong on the field, and forgets it when it changes', async () => {
    const user = userEvent.setup();
    mock.check.mockResolvedValueOnce({
      stored: null,
      problem: 'Enter all four numbers of the address, such as 203.0.113.5.',
    });
    const sample = await preview(user, {});
    const box = within(sample).getByRole('textbox', { name: "Reporter's IP address" });
    await user.type(box, '10.1{Enter}');
    await waitFor(() => expect(box).toHaveAccessibleDescription(/Enter all four numbers/));
    expect(mock.check).toHaveBeenCalledWith('IpAddress', '10.1');
    expect(box).toBeInvalid();
    // The focus stays in the box, so a screen reader is told in words.
    expect(within(sample).getByRole('status')).toHaveTextContent(/^Enter all four numbers/);

    await user.clear(box);
    expect(box).toBeValid();
    await user.type(box, '203.0.113.5');
    await user.click(within(sample).getByRole('button', { name: 'Check the answer' }));
    expect(await within(sample).findByText('A report would keep it as 203.0.113.5')).toBeInTheDocument();
    expect(dialog()).toBeInTheDocument();
  });

  it('shows a locked field to somebody who may not change it, and a restricted one to nobody who may not see it', async () => {
    const user = userEvent.setup();
    const sample = await preview(user, { locked: true, restricted: true });
    expect(within(sample).getByRole('textbox')).not.toHaveAttribute('readonly');

    await choose(user, /See it as/, 'Somebody who may not change locked fields');
    expect(within(sample).getByRole('textbox')).toHaveAttribute('readonly');
    expect(within(sample).getByRole('textbox')).toHaveAccessibleDescription(
      /Only people allowed to change locked fields can change this/,
    );
    expect(within(sample).queryByRole('button', { name: 'Check the answer' })).toBeNull();

    await choose(user, /See it as/, 'Somebody who may not see restricted fields');
    expect(within(sample).queryByRole('textbox')).toBeNull();
    expect(sample).not.toHaveTextContent("Reporter's IP address");
    expect(sample).toHaveTextContent('nothing on the report says that there is one');
  });

  it('offers no other reader for a field everybody can change and see', async () => {
    const sample = await preview(userEvent.setup(), {});
    expect(sample).toBeInTheDocument();
    expect(within(dialog()).queryByRole('button', { name: /See it as/ })).toBeNull();
  });

  it('says that a required field may not be left empty', async () => {
    const user = userEvent.setup();
    mock.check.mockResolvedValue({ stored: null, problem: null });
    const sample = await preview(user, { required: true });
    await user.click(within(sample).getByRole('button', { name: 'Check the answer' }));
    await waitFor(() =>
      expect(within(sample).getByRole('textbox')).toHaveAccessibleDescription(
        /could not be submitted while this is empty/,
      ),
    );
  });

  it('puts the refusal of an answer longer than any on the field', async () => {
    const user = userEvent.setup();
    const long = 'An answer is at most 200 characters.';
    mock.check.mockRejectedValueOnce(problem(400, 'validation', { errors: { Value: [long] } }));
    const sample = await preview(user, {});
    await user.type(within(sample).getByRole('textbox'), '1{Enter}');
    await waitFor(() => expect(within(sample).getByRole('textbox')).toHaveAccessibleDescription(new RegExp(long)));
    expect(within(dialog()).queryByText('Could not check the answer')).toBeNull();
  });

  it.each([
    ['YesNo', () => screen.getByRole('radio', { name: 'Not answered' })],
    ['Date', () => screen.getByLabelText(/^Reporter's IP address/)],
    ['Number', () => screen.getByRole('textbox', { name: "Reporter's IP address" })],
    ['ReferenceNumber', () => screen.getByRole('textbox', { name: "Reporter's IP address" })],
  ] as const)('draws the control of the kind %s, and passes axe', async (kind, control) => {
    await preview(userEvent.setup(), { kind });
    expect(control()).toBeInTheDocument();
    expect((await axe(dialog())).violations).toEqual([]);
  });

  it('switches on the edition it shows, and shows the field as it is now when somebody changed it meanwhile', async () => {
    const user = userEvent.setup();
    mock.active.mockRejectedValueOnce(problem(409, 'concurrency'));
    const sample = await preview(user, {});
    mock.list.mockResolvedValue(fields(field({ isActive: false, help: 'Changed by somebody', edition: 5 })));
    await user.click(within(dialog()).getByRole('button', { name: 'Switch on' }));
    expect(await screen.findByText('Not switched on: somebody changed this field')).toBeInTheDocument();
    await waitFor(() => expect(within(sample).getByRole('textbox')).toHaveAccessibleDescription('Changed by somebody'));

    await user.click(within(dialog()).getByRole('button', { name: 'Switch on' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(mock.active.mock.calls.map(([f, on]) => [(f as AddedField).edition, on])).toEqual([
      [4, true],
      [5, true],
    ]);
  });

  it('says that the field is gone when somebody deleted it meanwhile, and offers no switch', async () => {
    const user = userEvent.setup();
    mock.active.mockRejectedValue(problem(404, 'not-found'));
    await preview(user, {});
    mock.list.mockResolvedValue(fields(second));
    await user.click(within(dialog()).getByRole('button', { name: 'Switch on' }));
    expect(await screen.findByText('This field is no longer there')).toBeInTheDocument();
    expect(within(dialog()).queryByRole('button', { name: 'Switch on' })).toBeNull();
    await user.click(within(dialog()).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it('says that nothing prints a field yet, beside one that is set to print', async () => {
    const later = 'Reports will not print an added field until a later release.';
    await preview(userEvent.setup(), { prints: true });
    expect(within(dialog()).getByText(later)).toBeInTheDocument();
  });

  it('says nothing of that beside a field that does not print', async () => {
    await preview(userEvent.setup(), { prints: false });
    expect(within(dialog()).getByText('It does not print on the report.')).toBeInTheDocument();
    expect(within(dialog()).queryByText(/will not print/)).toBeNull();
  });

  it('says why one more cannot be switched on', async () => {
    const user = userEvent.setup();
    mock.active.mockRejectedValue(
      problem(400, 'validation', {
        errors: { IsActive: ['An agency has at most 40 added fields switched on at once.'] },
      }),
    );
    await preview(user, {});
    await user.click(within(dialog()).getByRole('button', { name: 'Switch on' }));
    expect(await screen.findByText('An agency has at most 40 added fields switched on at once.')).toBeInTheDocument();
  });
});

describe('order, off and delete', () => {
  it('moves a field by keyboard and saves the order once', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Change the order' }));
    within(dialog()).getByRole('button', { name: 'Move Portal report number up' }).focus();
    await user.keyboard('{Enter}');
    expect(
      within(dialog())
        .getAllByRole('listitem')
        .map((i) => i.textContent),
    ).toEqual(['1Portal report number', "2Reporter's IP address"]);
    expect(within(dialog()).getByText('Portal report number is now 1 of 2.')).toBeInTheDocument();
    expect((await axe(dialog())).violations).toEqual([]);
    // The button pressed is turned off at the top: the keyboard stays with the field.
    await waitFor(() =>
      expect(within(dialog()).getByRole('button', { name: 'Move Portal report number down' })).toHaveFocus(),
    );
    expect(mock.order).not.toHaveBeenCalled();

    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    await waitFor(() => expect(mock.order).toHaveBeenCalledWith(['f2', 'f1']));
    expect(await screen.findByText('The order of the fields is saved.')).toBeInTheDocument();
  });

  it('takes a field added meanwhile into the order when the save is refused', async () => {
    const user = userEvent.setup();
    mock.order.mockRejectedValueOnce(
      problem(409, 'concurrency', { detail: 'A field was added or deleted after you opened the list.' }),
    );
    show();
    await user.click(await screen.findByRole('button', { name: 'Change the order' }));
    await user.click(within(dialog()).getByRole('button', { name: 'Move Portal report number up' }));
    mock.list.mockResolvedValue(fields(field(), second, field({ id: 'f3', name: 'Added meanwhile' })));
    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    expect(await within(dialog()).findByText('Added meanwhile')).toBeInTheDocument();
    await user.click(within(dialog()).getByRole('button', { name: 'Save the order' }));
    await waitFor(() => expect(mock.order).toHaveBeenLastCalledWith(['f2', 'f1', 'f3']));
  });

  it('switches a field off and keeps the keyboard with it', async () => {
    const user = userEvent.setup();
    show();
    const off = await screen.findByRole('button', { name: "Switch off Reporter's IP address" });
    mock.list.mockResolvedValue(fields(field({ isActive: false }), second));
    await user.click(off);
    expect(await screen.findByText("“Reporter's IP address” is switched off.")).toBeInTheDocument();
    expect(mock.active).toHaveBeenCalledWith(expect.objectContaining({ id: 'f1', edition: 4 }), false);
    await waitFor(() =>
      expect(screen.getByRole('button', { name: "Preview and switch on Reporter's IP address" })).toHaveFocus(),
    );
  });

  it('deletes the edition it asked about, not one read again meanwhile, and keeps the keyboard with the field', async () => {
    const user = userEvent.setup();
    mock.remove.mockRejectedValue(problem(409, 'concurrency'));
    const { client } = showWithClient();
    await user.click(await screen.findByRole('button', { name: "Delete Reporter's IP address" }));
    mock.list.mockResolvedValue(fields(field({ name: 'Renamed meanwhile', edition: 9 }), second));
    await act(() => client.invalidateQueries());
    await waitFor(() => expect(mock.list).toHaveBeenCalledTimes(2));
    const question = screen.getByRole('alertdialog', { name: "Delete “Reporter's IP address” for good?" });
    await user.click(within(question).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(mock.remove).toHaveBeenCalledTimes(1));
    expect(mock.remove.mock.calls[0]?.[0]).toMatchObject({ id: 'f1', edition: 4 });
    expect(await screen.findByText('Nothing was changed: somebody changed this field first')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Preview Renamed meanwhile' })).toHaveFocus());
  });

  it('deletes a field only once that is confirmed', async () => {
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: 'Delete Portal report number' }));
    const question = screen.getByRole('alertdialog', { name: 'Delete “Portal report number” for good?' });
    expect(mock.remove).not.toHaveBeenCalled();
    mock.list.mockResolvedValue(fields(field()));
    await user.click(within(question).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('“Portal report number” is deleted.')).toBeInTheDocument();
    expect(mock.remove).toHaveBeenCalledWith(expect.objectContaining({ id: 'f2', edition: 1 }));
    expect(screen.queryByRole('heading', { name: 'Portal report number' })).toBeNull();
  });
});
