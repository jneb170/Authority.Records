// The narrative templates screen mounted with the API replaced: what it lists, that a template's text is shown as text and
// never as markup (an administrator types it, and writers read it), what it sends, and where a refusal lands.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { NarrativeTemplate, TemplateRole } from './api';

const mock = vi.hoisted(() => ({
  list: vi.fn<() => Promise<NarrativeTemplate[]>>(),
  create: vi.fn(),
  update: vi.fn(),
  active: vi.fn(),
  hide: vi.fn(),
  roles: vi.fn<() => Promise<TemplateRole[]>>(),
  permissions: ['admin.picklists'] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'u', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  narrativeTemplatesQuery: { queryKey: ['narrative-templates', 'agency'], queryFn: () => mock.list() },
  templateRolesQuery: { queryKey: ['narrative-templates', 'roles'], queryFn: () => mock.roles() },
  createNarrativeTemplate: (...args: unknown[]) => mock.create(...args) as unknown,
  updateNarrativeTemplate: (...args: unknown[]) => mock.update(...args) as unknown,
  setNarrativeTemplateActive: (...args: unknown[]) => mock.active(...args) as unknown,
  setNarrativeTemplateHidden: (...args: unknown[]) => mock.hide(...args) as unknown,
}));

const { NarrativeTemplatesScreen } = await import('./NarrativeTemplatesScreen');

const template = (over: Partial<NarrativeTemplate> = {}): NarrativeTemplate => ({
  id: 't1',
  name: 'Burglary',
  offenseCodes: ['220'],
  text: 'Entry:\n[how]',
  isActive: true,
  lastChangedUtc: '2026-12-01T10:00:00',
  edition: 3,
  from: 'Agency',
  role: null,
  roleName: null,
  roleRetired: false,
  hidden: false,
  hiddenForRoles: [],
  ...over,
});

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NarrativeTemplatesScreen />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  mock.permissions = ['admin.picklists'];
  mock.list.mockReset().mockResolvedValue([template(), template({ id: 't2', name: 'General', offenseCodes: [], isActive: false })]);
  mock.create.mockReset().mockResolvedValue(template());
  mock.update.mockReset().mockResolvedValue(template());
  mock.active.mockReset().mockResolvedValue(template());
  mock.hide.mockReset().mockResolvedValue(undefined);
  mock.roles.mockReset().mockResolvedValue([
    { role: 'Officer', name: 'Officer' },
    { role: 'Investigator', name: 'Detective' },
  ]);
});

describe('the narrative templates screen', () => {
  it('lists the templates with their codes and state, and passes axe', async () => {
    const { container } = show();
    const list = await screen.findByRole('list', { name: 'Templates for everybody in the agency' });
    const items = within(list).getAllByRole('listitem');
    const burglary = items[0] as HTMLElement;
    const general = items[1] as HTMLElement;
    expect(within(burglary).getByRole('heading', { name: 'Burglary' })).toBeInTheDocument();
    expect(burglary).toHaveTextContent('On · Offense codes: 220');
    expect(general).toHaveTextContent('Off · Offered for every report');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('lists its roles’ and the region’s apart from its own, and passes axe', async () => {
    mock.list.mockResolvedValue([
      template({ hiddenForRoles: ['Investigator'] }),
      template({ id: 'r', name: 'Follow-up', from: 'Role', role: 'Investigator', roleName: 'Detective' }),
      template({ id: 'k', name: 'Bike patrol', from: 'Role', role: 'Bike', roleName: 'Bike unit', roleRetired: true }),
      template({ id: 'j', name: 'Family violence', from: 'Region' }),
    ]);
    const { container } = show();
    const own = await screen.findByRole('list', { name: 'Templates for everybody in the agency' });
    expect(within(own).getAllByRole('heading').map((h) => h.textContent)).toEqual(['Burglary']);
    await waitFor(() => expect(own).toHaveTextContent('Hidden from: Detective'));

    const roles = screen.getByRole('list', { name: 'Templates for one role' });
    expect(within(roles).getAllByRole('heading').map((h) => h.textContent)).toEqual(['Bike patrol', 'Follow-up']);
    // A retired role's is kept: shown, and nothing to press.
    const [kept, followUp] = within(roles).getAllByRole('listitem') as [HTMLElement, HTMLElement];
    expect(kept).toHaveTextContent('For Bike unit · Kept');
    expect(kept).toHaveTextContent('The role is retired.');
    expect(within(kept).queryByRole('button')).toBeNull();
    expect(followUp).toHaveTextContent('For Detective · On');
    expect(within(followUp).getByRole('button', { name: 'Change Follow-up' })).toBeInTheDocument();
    // Hiding one role's own template from it is switching it off.
    expect(within(followUp).queryByRole('button', { name: /Hide by role/ })).toBeNull();

    // The region's can be hidden and not changed.
    const region = screen.getByRole('list', { name: 'Templates from the region' });
    expect(within(region).getAllByRole('button').map((b) => b.textContent)).toEqual([
      'Hide Family violence',
      'Hide by role Family violence',
    ]);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('hides one of the region’s from the whole agency, and shows it again', async () => {
    mock.list.mockResolvedValue([template({ id: 'j', name: 'Family violence', from: 'Region' })]);
    const u = userEvent.setup();
    show();
    await screen.findByRole('list', { name: 'Templates from the region' });
    mock.list.mockResolvedValue([template({ id: 'j', name: 'Family violence', from: 'Region', hidden: true })]);
    await u.click(screen.getByRole('button', { name: 'Hide Family violence' }));
    await waitFor(() => expect(mock.hide).toHaveBeenLastCalledWith('j', true));
    expect(await screen.findByText(/Hidden from the agency/)).toBeInTheDocument();
    // Nobody is offered it, so there is no role to hide it from.
    expect(screen.queryByRole('button', { name: /Hide by role/ })).toBeNull();
    await u.click(screen.getByRole('button', { name: 'Show Family violence' }));
    await waitFor(() => expect(mock.hide).toHaveBeenLastCalledWith('j', false));
  });

  it('hides a template by role, sending only the roles that changed', async () => {
    mock.list.mockResolvedValue([template({ hiddenForRoles: ['Officer'] })]);
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Hide by role Burglary' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByRole('checkbox', { name: 'Officer' })).toBeChecked();
    await u.click(within(dialog).getByRole('checkbox', { name: 'Detective' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.hide.mock.calls).toEqual([['t1', true, 'Investigator']]));
    expect(await screen.findByText('Who is offered "Burglary" is saved.')).toBeInTheDocument();
  });

  it('keeps what was saved when a later role is refused, and sends only the rest again', async () => {
    mock.hide.mockResolvedValueOnce(undefined).mockRejectedValueOnce(
      new ApiProblem(422, { title: 'Refused', status: 422, code: 'rule', detail: 'That role is retired.' }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Hide by role Burglary' }));
    const dialog = await screen.findByRole('dialog');
    await u.click(within(dialog).getByRole('checkbox', { name: 'Officer' }));
    await u.click(within(dialog).getByRole('checkbox', { name: 'Detective' }));
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('That role is retired.')).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.hide.mock.calls).toEqual([
        ['t1', true, 'Officer'],
        ['t1', true, 'Investigator'],
        ['t1', true, 'Investigator'],
      ]),
    );
  });

  it('reads the list again when a change is refused, so that it shows what is there now', async () => {
    mock.active.mockRejectedValue(new ApiProblem(404, { title: 'Not found', status: 404, code: 'not-found' }));
    const u = userEvent.setup();
    show();
    const press = await screen.findByRole('button', { name: 'Switch off Burglary' });
    mock.list.mockResolvedValue([template({ id: 't2', name: 'General' })]);
    await u.click(press);
    expect(await screen.findByText('Not found')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('heading', { name: 'Burglary' })).not.toBeInTheDocument());
  });

  it('gives a new template to one role', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'New template' }));
    const dialog = await screen.findByRole('dialog');
    await u.click(await within(dialog).findByRole('button', { name: /Everybody in the agency/ }));
    await u.click(await screen.findByRole('option', { name: 'The role Detective' }));
    await u.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Follow-up');
    await u.type(within(dialog).getByRole('textbox', { name: /^Text/ }), 'Lead:');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.create).toHaveBeenCalledWith({ name: 'Follow-up', offenseCodes: [], text: 'Lead:', kind: null, role: 'Investigator' }),
    );
  });

  it('says so when the roles cannot be read', async () => {
    mock.roles.mockRejectedValue(new Error('offline'));
    show();
    expect(await screen.findByText('Could not load the roles a template can be for or be hidden from')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Hide by role/ })).not.toBeInTheDocument();
  });

  it('shows a template written with markup as text, never as markup', async () => {
    mock.list.mockResolvedValue([template({ name: '<b>Bold</b>', text: '<img src=x onerror="alert(1)"> [prompt]' })]);
    const { container } = show();
    expect(await screen.findByRole('heading', { name: '<b>Bold</b>' })).toBeInTheDocument();
    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('b')).toBeNull();
    expect(container).toHaveTextContent('<img src=x onerror="alert(1)"> [prompt]');
  });

  it('sends a new template with its codes upper-cased and listed once', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'New template' }));
    const dialog = await screen.findByRole('dialog');
    await u.type(within(dialog).getByRole('textbox', { name: /^Name/ }), '  Assault ');
    await u.type(within(dialog).getByRole('textbox', { name: /^Offense codes/ }), '13a, 13B\n13a');
    await u.type(within(dialog).getByRole('textbox', { name: /^Text/ }), 'Account:');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.create).toHaveBeenCalledWith({ name: 'Assault', offenseCodes: ['13A', '13B'], text: 'Account:', kind: null }));
    expect(await screen.findByText('"Assault" is saved.')).toBeInTheDocument();
  });

  it('asks for a name and text before sending anything', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'New template' }));
    const dialog = await screen.findByRole('dialog');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Enter a name.')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter the text of the template.')).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /^Name/ })).toHaveFocus());
    expect(mock.create).not.toHaveBeenCalled();
  });

  it("puts the server's refusal of a code on the codes field and keeps what was typed", async () => {
    mock.create.mockRejectedValue(
      new ApiProblem(400, {
        title: 'Validation',
        status: 400,
        code: 'validation',
        errors: { OffenseCodes: ['Not NIBRS offense codes: ZZZ.'] },
      }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'New template' }));
    const dialog = await screen.findByRole('dialog');
    await u.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Odd');
    await u.type(within(dialog).getByRole('textbox', { name: /^Offense codes/ }), 'ZZZ');
    await u.type(within(dialog).getByRole('textbox', { name: /^Text/ }), 'Typed text');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText('Not NIBRS offense codes: ZZZ.')).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /^Offense codes/ })).toHaveFocus());
    expect(within(dialog).getByRole('textbox', { name: /^Text/ })).toHaveValue('Typed text');
  });

  it('sends a change with the edition it was made from, and shows the newer one after a refusal', async () => {
    mock.update.mockRejectedValueOnce(new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'This narrative template was changed.' }));
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Change Burglary' }));
    const dialog = await screen.findByRole('dialog');
    mock.list.mockResolvedValue([template({ text: 'Theirs', edition: 4 })]);
    await u.type(within(dialog).getByRole('textbox', { name: /^Text/ }), ' mine');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenCalledWith('t1', { name: 'Burglary', offenseCodes: ['220'], text: 'Entry:\n[how] mine', kind: null, edition: 3 }),
    );
    // What was typed stays until the dialog is closed; opened again, it holds what somebody else saved.
    expect(await within(dialog).findByText('Not saved: this template has changed since you opened it')).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /^Text/ })).toHaveValue('Entry:\n[how] mine');
    await u.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await u.click(await screen.findByRole('button', { name: 'Discard' }));
    await u.click(await screen.findByRole('button', { name: 'Change Burglary' }));
    const again = await screen.findByRole('dialog');
    expect(within(again).getByRole('textbox', { name: /^Text/ })).toHaveValue('Theirs');
    await u.click(within(again).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenLastCalledWith('t1', expect.objectContaining({ text: 'Theirs', edition: 4 })));
  });

  it('switches a template off and on', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /Switch off Burglary/ }));
    await waitFor(() => expect(mock.active).toHaveBeenCalledWith('t1', false));
    await u.click(await screen.findByRole('button', { name: /Switch on General/ }));
    await waitFor(() => expect(mock.active).toHaveBeenCalledWith('t2', true));
  });

  it('offers nothing and reads nothing without admin.picklists', async () => {
    mock.permissions = ['picklist.read'];
    show();
    expect(await screen.findByText('Your role cannot manage narrative templates.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New template' })).toBeNull();
    expect(mock.list).not.toHaveBeenCalled();
  });
});
