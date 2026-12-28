// A person's own narrative templates on My settings with the API replaced: their own and the ones they are given, the warning
// against facts of a real report, what is sent, and what a person who can keep none is told.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { MyNarrativeTemplate, MyNarrativeTemplates } from './templatesApi';

const mock = vi.hoisted(() => ({
  read: vi.fn<() => Promise<MyNarrativeTemplates>>(),
  create: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  hide: vi.fn(),
  permissions: [] as string[],
}));
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./templatesApi', async (original) => ({
  ...(await original<typeof import('./templatesApi')>()),
  myNarrativeTemplatesQuery: { queryKey: ['narrative-templates', 'mine'], queryFn: () => mock.read() },
  createMyNarrativeTemplate: (...args: unknown[]) => mock.create(...args) as unknown,
  updateMyNarrativeTemplate: (...args: unknown[]) => mock.update(...args) as unknown,
  deleteMyNarrativeTemplate: (...args: unknown[]) => mock.remove(...args) as unknown,
  hideNarrativeTemplateFromMe: (...args: unknown[]) => mock.hide(...args) as unknown,
}));

const { TemplatesSection } = await import('./TemplatesSection');

const template = (over: Partial<MyNarrativeTemplate> = {}): MyNarrativeTemplate => ({
  id: 'm1',
  name: 'My theft',
  offenseCodes: ['23H'],
  text: 'Taken: [what]',
  from: 'User',
  roleName: null,
  hidden: false,
  edition: 4,
  lastChangedUtc: '2026-12-01T10:00:00',
  ...over,
});
const agencys = template({ id: 'a1', name: 'Burglary', from: 'Agency', edition: null });
const roles = template({ id: 'o1', name: 'Follow-up', from: 'Role', roleName: 'Detective', edition: null, hidden: true });
const mine = (over: Partial<MyNarrativeTemplates> = {}): MyNarrativeTemplates => ({
  ownAllowed: true,
  canSave: true,
  templates: [template(), roles, agencys],
  ...over,
});

const show = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <TemplatesSection />
    </QueryClientProvider>,
  );

const user = userEvent.setup();
const press = async (name: string) => user.click(await screen.findByRole('button', { name }));
const notFound = new ApiProblem(404, { title: 'Not found', status: 404, code: 'not-found' });

beforeEach(() => {
  mock.permissions = ['records.write', 'picklist.read'];
  mock.read.mockReset().mockResolvedValue(mine());
  for (const f of [mock.create, mock.update, mock.remove, mock.hide]) f.mockReset().mockResolvedValue(undefined);
});

describe('my narrative templates', () => {
  it('lists my own, and the ones I am given with whose they are, and passes axe', async () => {
    const { container } = show();
    const own = await screen.findByRole('list', { name: 'Your own templates' });
    expect(within(own).getAllByRole('heading').map((h) => h.textContent)).toEqual(['My theft']);
    await user.click(screen.getByText(/Templates you are given \(2, 1 hidden\)/));
    const [role, agency] = within(screen.getByRole('list', { name: 'Templates you are given' })).getAllByRole('listitem');
    expect(role).toHaveTextContent('From your role Detective · Hidden from your list');
    expect(agency).toHaveTextContent('From your agency · Offered to you');
    // The ones given are not mine to change.
    expect(screen.queryByRole('button', { name: 'Change Burglary' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('warns against facts of a real report before anything is typed, and sends the new template', async () => {
    show();
    await press('New template');
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('No facts of a real report')).toBeInTheDocument();
    // Read with the title: the focus lands past the warning, on the name.
    expect(dialog).toHaveAccessibleDescription(/No facts of a real report/);
    expect(dialog).toHaveTextContent('Leave out names, dates of birth, addresses, plates and case numbers.');
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Assault');
    await user.type(within(dialog).getByRole('textbox', { name: /^Text/ }), 'Injury:');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.create).toHaveBeenCalledWith({ name: 'Assault', offenseCodes: [], text: 'Injury:', kind: null }));
    expect(await screen.findByText('"Assault" is saved.')).toBeInTheDocument();
  });

  it('sends a change with its edition, warns again, and keeps what was typed after a refusal', async () => {
    mock.update.mockRejectedValue(new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency' }));
    show();
    await press('Change My theft');
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('No facts of a real report')).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /^Text/ }), ' from');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenCalledWith('m1', {
        name: 'My theft',
        offenseCodes: ['23H'],
        text: 'Taken: [what] from',
        kind: null,
        edition: 4,
      }),
    );
    expect(await within(dialog).findByText('Not saved: this template has changed since you opened it')).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /^Text/ })).toHaveValue('Taken: [what] from');
  });

  it('deletes one for good after asking, and puts the focus on the section', async () => {
    show();
    await screen.findByRole('list', { name: 'Your own templates' });
    mock.read.mockResolvedValue(mine({ templates: [agencys] }));
    await press('Delete My theft');
    const ask = await screen.findByRole('alertdialog', { name: 'Delete this template?' });
    expect(mock.remove).not.toHaveBeenCalled();
    await user.click(within(ask).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(mock.remove).toHaveBeenCalledWith('m1'));
    expect(await screen.findByText('You have no templates of your own yet.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Narrative templates' })).toHaveFocus());
  });

  it('leaves the focus on the button when the delete fails, the template still there', async () => {
    mock.remove.mockRejectedValue(new ApiProblem(503, { title: 'Unavailable', status: 503 }));
    show();
    await press('Delete My theft');
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('Could not delete the template')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Delete My theft' })).toHaveFocus());
  });

  it('says one was deleted already, and reads the list again', async () => {
    mock.remove.mockRejectedValue(notFound);
    show();
    await press('Delete My theft');
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('"My theft" was deleted already.')).toBeInTheDocument();
    expect(mock.read).toHaveBeenCalledTimes(2);
  });

  it('takes one I am given off my own list, and brings one back', async () => {
    show();
    await user.click(await screen.findByText(/Templates you are given/));
    await press('Hide Burglary');
    await waitFor(() => expect(mock.hide).toHaveBeenLastCalledWith('a1', true));
    await screen.findByText(/"Burglary" is off your list/);
    await press('Show Follow-up');
    await waitFor(() => expect(mock.hide).toHaveBeenLastCalledWith('o1', false));
  });

  it('offers no delete while another change is on its way, which would drop it', async () => {
    let finish: (value: unknown) => void = () => undefined;
    mock.hide.mockReturnValue(new Promise((resolve) => (finish = resolve)));
    show();
    await user.click(await screen.findByText(/Templates you are given/));
    await press('Hide Burglary');
    expect(screen.getByRole('button', { name: 'Delete My theft' })).toBeDisabled();
    finish(undefined);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Delete My theft' })).toBeEnabled());
  });

  it('keeps mine to read and delete where the agency allows none', async () => {
    mock.read.mockResolvedValue(mine({ ownAllowed: false }));
    show();
    expect(await screen.findByText(/Your agency does not let people keep templates of their own/)).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Your own templates' })).toHaveTextContent('Yours, not offered here');
    expect(screen.queryByRole('button', { name: 'New template' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Change My theft' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Delete My theft' })).toBeInTheDocument();
  });

  it('offers no change to a demo account several visitors share', async () => {
    mock.read.mockResolvedValue(mine({ canSave: false, templates: [agencys] }));
    show();
    expect(await screen.findByText(/This demo account is shared by several visitors/)).toBeInTheDocument();
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('says mine are not offered to a role that is offered none', async () => {
    mock.permissions = ['records.write'];
    mock.read.mockResolvedValue(mine({ templates: [template()] }));
    show();
    expect(await screen.findByText(/Your role is offered no templates in this agency/)).toBeInTheDocument();
  });

  it('shows and reads nothing without records.write', () => {
    mock.permissions = ['records.read', 'picklist.read'];
    const { container } = show();
    expect(container).toBeEmptyDOMElement();
    expect(mock.read).not.toHaveBeenCalled();
  });
});
