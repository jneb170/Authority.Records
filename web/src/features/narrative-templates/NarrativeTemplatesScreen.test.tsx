// The narrative templates screen mounted with the API replaced: what it lists, that a template's text is shown as text and
// never as markup (an administrator types it, and writers read it), what it sends, and where a refusal lands.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { NarrativeTemplate } from './api';

const mock = vi.hoisted(() => ({
  list: vi.fn<() => Promise<NarrativeTemplate[]>>(),
  create: vi.fn(),
  update: vi.fn(),
  active: vi.fn(),
  permissions: ['admin.picklists'] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'u', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  // The real one but for its read, so what it leaves out is what the screen leaves out.
  narrativeTemplatesQuery: { ...(await original<typeof import('./api')>()).narrativeTemplatesQuery, queryFn: () => mock.list() },
  createNarrativeTemplate: (...args: unknown[]) => mock.create(...args) as unknown,
  updateNarrativeTemplate: (...args: unknown[]) => mock.update(...args) as unknown,
  setNarrativeTemplateActive: (...args: unknown[]) => mock.active(...args) as unknown,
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
});

describe('the narrative templates screen', () => {
  it('lists the templates with their codes and state, and passes axe', async () => {
    const { container } = show();
    const list = await screen.findByRole('list', { name: 'Narrative templates' });
    const items = within(list).getAllByRole('listitem');
    const burglary = items[0] as HTMLElement;
    const general = items[1] as HTMLElement;
    expect(within(burglary).getByRole('heading', { name: 'Burglary' })).toBeInTheDocument();
    expect(burglary).toHaveTextContent('On · Offense codes: 220');
    expect(general).toHaveTextContent('Off · Offered for every report');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('lists the agency’s own and leaves out its roles’ and the region’s, which it cannot tell apart yet', async () => {
    mock.list.mockResolvedValue([
      template(),
      template({ id: 'r', name: 'Follow-up', from: 'Role', role: 'Investigator', roleName: 'Investigator' }),
      template({ id: 'j', name: 'Region’s', from: 'Region' }),
    ]);
    show();
    const list = await screen.findByRole('list', { name: 'Narrative templates' });
    expect(within(list).getAllByRole('heading').map((h) => h.textContent)).toEqual(['Burglary']);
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
    await waitFor(() => expect(mock.create).toHaveBeenCalledWith({ name: 'Assault', offenseCodes: ['13A', '13B'], text: 'Account:' }));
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
      expect(mock.update).toHaveBeenCalledWith('t1', { name: 'Burglary', offenseCodes: ['220'], text: 'Entry:\n[how] mine', edition: 3 }),
    );
    // What was typed stays until the dialog is closed; opened again, it holds what somebody else saved.
    expect(await within(dialog).findByText(/This narrative template was changed/)).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /^Text/ })).toHaveValue('Entry:\n[how] mine');
    await u.click(within(dialog).getByRole('button', { name: 'Cancel' }));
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
