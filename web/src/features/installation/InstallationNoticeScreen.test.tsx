// The Installation notice screen with the API replaced: what is set now, setting and changing it, that a notice somebody
// else set is never replaced or taken away unseen, and that typing survives it.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { resetUnsavedChangesForTests, unsavedChanges } from '../../components/useUnsavedGuard';
import { installationNoticeSettingQuery, type InstallationNotice } from '../../layout/maintenanceNotice';

const mock = vi.hoisted(() => ({
  get: vi.fn<() => Promise<unknown>>(),
  put: vi.fn<(message: string, at: string, version: string | null) => Promise<unknown>>(),
  del: vi.fn<(version: string) => Promise<unknown>>(),
}));
vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: {
    GET: () => mock.get(),
    PUT: (_: string, o: { body: { message: string; atUtc: string; expectedVersion: string | null } }) =>
      mock.put(o.body.message, o.body.atUtc, o.body.expectedVersion),
    DELETE: (_: string, o: { params: { query: { expectedVersion: string } } }) =>
      mock.del(o.params.query.expectedVersion),
  },
  unwrap: (call: () => Promise<unknown>) => call(),
}));

const { InstallationNoticeScreen } = await import('./InstallationNoticeScreen');

const notice = (over: Partial<InstallationNotice> = {}): InstallationNotice => ({
  message: 'A new version tonight.',
  atUtc: '2099-12-08T09:07:00Z',
  setAtUtc: '2026-12-07T01:00:00Z',
  setBy: 'Sam Super',
  version: 'v1',
  ...over,
});
const problem = (status: number, code: string, errors?: Record<string, string[]>) =>
  new ApiProblem(status, { status, code, title: code, ...(errors ? { errors } : {}) });

let client: QueryClient;
function show(current: InstallationNotice | null) {
  mock.get.mockResolvedValue(current ?? undefined);
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <InstallationNoticeScreen />
    </QueryClientProvider>,
  );
}
const now = () => screen.getByRole('region', { name: 'The notice now' });
const message = () => screen.getByRole('textbox', { name: /^Message/ });
const time = () => screen.getByRole('textbox', { name: /time/i });
const date = () => document.getElementById('installation-notice-at') as HTMLInputElement;

beforeEach(() => {
  mock.get.mockReset();
  mock.put.mockReset();
  mock.del.mockReset();
  resetUnsavedChangesForTests();
});

describe('the Installation notice screen', () => {
  it('sets the first notice in UTC, shows it, and passes axe', async () => {
    const u = userEvent.setup();
    const { container } = show(null);
    expect(await screen.findByText('No notice is set.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Take the notice away' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);

    await u.type(message(), '  A new version tonight. ');
    await u.type(date(), '2099-12-08');
    await u.type(time(), '0907');
    expect(unsavedChanges.any()).toBe(true);
    mock.put.mockResolvedValue(notice());
    await u.click(screen.getByRole('button', { name: 'Set the notice' }));

    await waitFor(() => expect(mock.put).toHaveBeenCalledWith('A new version tonight.', '2099-12-08T09:07:00Z', null));
    expect(await screen.findByText(/The notice is set/)).toBeInTheDocument();
    expect(now()).toHaveTextContent('A new version tonight.');
    expect(now()).toHaveTextContent('Dec 8, 2099, 09:07 UTC');
    expect(now()).toHaveTextContent('by Sam Super');
    expect(unsavedChanges.any()).toBe(false);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('refuses a missing message, a half-entered time and a time gone by before asking the server', async () => {
    const u = userEvent.setup();
    show(null);
    await u.click(await screen.findByRole('button', { name: 'Set the notice' }));
    expect(await screen.findByRole('link', { name: 'Message: Write the message.' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Enter the date and time the maintenance begins/ })).toBeInTheDocument();

    await u.type(message(), 'Late.');
    await u.type(date(), '2020-01-01');
    await u.click(screen.getByRole('button', { name: 'Set the notice' }));
    expect(await screen.findByRole('link', { name: /Enter both a date and a time/ })).toBeInTheDocument();
    await u.type(time(), '1200');
    await u.click(screen.getByRole('button', { name: 'Set the notice' }));
    expect(await screen.findByRole('link', { name: /Choose a time still to come/ })).toBeInTheDocument();
    expect(mock.put).not.toHaveBeenCalled();
  });

  it('starts from the notice there now, and puts what the server refuses on its field', async () => {
    const u = userEvent.setup();
    show(notice());
    expect(await screen.findByRole('button', { name: 'Change the notice' })).toBeInTheDocument();
    expect(message()).toHaveValue('A new version tonight.');
    expect(date()).toHaveValue('2099-12-08');
    expect(time()).toHaveValue('09:07');

    mock.put.mockRejectedValue(problem(400, 'validation', { AtUtc: ['Choose a later time.'] }));
    await u.type(message(), ' Save your work.');
    await u.click(screen.getByRole('button', { name: 'Change the notice' }));
    expect(await screen.findByRole('link', { name: /Choose a later time/ })).toBeInTheDocument();
    expect(mock.put).toHaveBeenCalledWith('A new version tonight. Save your work.', '2099-12-08T09:07:00Z', 'v1');
  });

  it('says so when nothing was changed', async () => {
    const u = userEvent.setup();
    show(notice());
    mock.put.mockResolvedValue(notice());
    await u.click(await screen.findByRole('button', { name: 'Change the notice' }));
    expect(await screen.findByText(/Nothing was changed/)).toBeInTheDocument();
  });

  it('shows a colleague’s notice set meanwhile before replacing it, and keeps what is typed', async () => {
    const u = userEvent.setup();
    show(null);
    await screen.findByText('No notice is set.');
    await u.type(message(), 'Mine.');
    await u.type(date(), '2099-12-09');
    await u.type(time(), '0100');

    const theirs = notice({ message: 'Theirs.', version: 'v2' });
    mock.get.mockResolvedValue(theirs);
    // Read again on its own (the window's focus) while this form is half written: the typing and what it began from stay.
    await act(() => client.invalidateQueries({ queryKey: installationNoticeSettingQuery.queryKey }));
    await waitFor(() => expect(now()).toHaveTextContent('Theirs.'));
    expect(message()).toHaveValue('Mine.');

    mock.put.mockRejectedValueOnce(problem(409, 'concurrency'));
    await u.click(screen.getByRole('button', { name: 'Change the notice' }));
    expect(await screen.findByText(/Someone else set a notice since you opened this one/)).toBeInTheDocument();
    expect(mock.put).toHaveBeenLastCalledWith('Mine.', '2099-12-09T01:00:00Z', null);
    expect(message()).toHaveValue('Mine.');

    mock.put.mockResolvedValueOnce(notice({ message: 'Mine.', version: 'v3' }));
    await u.click(screen.getByRole('button', { name: 'Change the notice' }));
    await waitFor(() => expect(mock.put).toHaveBeenLastCalledWith('Mine.', '2099-12-09T01:00:00Z', 'v2'));
    await waitFor(() => expect(now()).toHaveTextContent('Mine.'));
  });

  it('puts nothing back over a colleague’s notice when nothing was typed', async () => {
    const u = userEvent.setup();
    show(notice());
    await screen.findByRole('heading', { name: 'Change the notice' });
    mock.put.mockRejectedValueOnce(problem(409, 'concurrency'));
    mock.get.mockResolvedValue(notice({ message: 'Theirs.', version: 'v2' }));
    await u.click(screen.getByRole('button', { name: 'Change the notice' }));

    expect(await screen.findByText(/so nothing was saved\. Theirs is shown below\./)).toBeInTheDocument();
    expect(mock.put).toHaveBeenLastCalledWith('A new version tonight.', expect.any(String), 'v1');
    await waitFor(() => expect(message()).toHaveValue('Theirs.'));
    expect(unsavedChanges.any()).toBe(false);

    // Pressed again, it sends theirs against theirs, which changes nothing.
    mock.put.mockResolvedValue(notice({ message: 'Theirs.', version: 'v2' }));
    await u.click(screen.getByRole('button', { name: 'Change the notice' }));
    expect(await screen.findByText(/Nothing was changed/)).toBeInTheDocument();
    expect(mock.put).toHaveBeenLastCalledWith('Theirs.', expect.any(String), 'v2');
  });

  it('starts an untouched form over from a notice read again', async () => {
    show(notice());
    await screen.findByRole('button', { name: 'Change the notice' });
    mock.get.mockResolvedValue(notice({ message: 'Theirs.', version: 'v2' }));
    await act(() => client.invalidateQueries({ queryKey: installationNoticeSettingQuery.queryKey }));
    await waitFor(() => expect(message()).toHaveValue('Theirs.'));
    expect(unsavedChanges.any()).toBe(false);
  });

  it('takes the notice away once confirmed, and the focus stays on the page', async () => {
    const u = userEvent.setup();
    show(notice());
    await u.click(await screen.findByRole('button', { name: 'Take the notice away' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Take the notice away?' });
    expect(mock.del).not.toHaveBeenCalled();
    mock.del.mockResolvedValue(undefined);
    await u.click(within(dialog).getByRole('button', { name: 'Take it away' }));

    await waitFor(() => expect(mock.del).toHaveBeenCalledWith('v1'));
    expect(await screen.findByText('No notice is set.')).toBeInTheDocument();
    await waitFor(() => expect(message()).toHaveValue(''));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'The notice now' })).toHaveFocus());
  });

  it('takes nothing away when a colleague changed the notice, and shows theirs', async () => {
    const u = userEvent.setup();
    show(notice());
    await u.click(await screen.findByRole('button', { name: 'Take the notice away' }));
    mock.get.mockResolvedValue(notice({ message: 'Theirs.', version: 'v2' }));
    mock.del.mockRejectedValue(problem(409, 'concurrency'));
    await u.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Take it away' }));
    expect(await screen.findByText(/nothing was taken away/)).toBeInTheDocument();
    await waitFor(() => expect(now()).toHaveTextContent('Theirs.'));
    // The button that opened the question was disabled meanwhile, so the focus would be lost.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'The notice now' })).toHaveFocus());
  });

  it('says a notice whose time has passed is seen by nobody, and starts a blank form', async () => {
    show(notice({ atUtc: '2020-01-01T00:00:00Z' }));
    expect(await screen.findByText('Its time has passed, so nobody sees it any more.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Set the notice' })).toBeInTheDocument();
    expect(message()).toHaveValue('');
  });
});
