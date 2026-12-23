// The Former administrators' templates screen with the API replaced: who left how many, that a delete is asked about first and
// says it is unread, that the list is read again after it, and what a refusal does.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { FormerAdministrator } from './formerAdministratorsApi';

const mock = vi.hoisted(() => ({
  get: vi.fn<(path: string) => Promise<unknown>>(),
  del: vi.fn<(path: string, userId: string) => Promise<unknown>>(),
}));
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: {
    GET: (path: string) => mock.get(path),
    DELETE: (path: string, o: { params: { path: { userId: string } } }) => mock.del(path, o.params.path.userId),
  },
  unwrap: (call: () => Promise<unknown>) => call(),
}));

const { FormerAdministratorsScreen } = await import('./FormerAdministratorsScreen');

const route = '/api/v1/installation/former-administrators';
const lee: FormerAdministrator = {
  userId: 'u-lee',
  name: 'Lee Marsh',
  email: 'lee.marsh@region.example',
  jurisdiction: 'Travis County',
  count: 3,
};
const kim: FormerAdministrator = {
  userId: 'u-kim',
  name: 'Kim Osei',
  email: 'kim.osei@region.example',
  jurisdiction: null,
  count: 1,
};

function show() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <FormerAdministratorsScreen />
    </QueryClientProvider>,
  );
}
const askFor = async (u: ReturnType<typeof userEvent.setup>, name: string) => {
  await u.click(await screen.findByRole('button', { name: `Delete the templates ${name} kept` }));
  return screen.findByRole('alertdialog', { name: 'Delete their narrative templates?' });
};

beforeEach(() => {
  mock.get.mockReset();
  mock.del.mockReset().mockResolvedValue(undefined);
});

describe('the Former administrators’ templates screen', () => {
  it('says who left how many, and passes axe', async () => {
    mock.get.mockResolvedValue([lee, kim]);
    const { container } = show();

    const row = await screen.findByRole('row', { name: /Lee Marsh/ });
    expect(row).toHaveTextContent('lee.marsh@region.example');
    expect(row).toHaveTextContent('Travis County');
    expect(row).toHaveTextContent('3');
    expect(screen.getByRole('row', { name: /Kim Osei/ })).toHaveTextContent('No longer there');
    expect(screen.getByRole('link', { name: 'Jurisdictions' })).toHaveAttribute('href', '/super/jurisdictions');
    expect(mock.get).toHaveBeenCalledWith(`${route}/narrative-templates`);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks first, deletes one person’s unread, and reads the list again', async () => {
    const u = userEvent.setup();
    mock.get.mockResolvedValueOnce([lee, kim]).mockResolvedValue([kim]);
    show();

    let ask = await askFor(u, 'Lee Marsh');
    expect(ask).toHaveTextContent(
      'The 3 templates Lee Marsh kept for themselves are deleted for good, without being shown to you.',
    );
    await u.click(within(ask).getByRole('button', { name: 'Cancel' }));
    expect(mock.del).not.toHaveBeenCalled();

    ask = await askFor(u, 'Lee Marsh');
    await u.click(within(ask).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('The narrative templates Lee Marsh kept are deleted.')).toBeInTheDocument();
    expect(mock.del.mock.calls).toEqual([[`${route}/{userId}/narrative-templates`, 'u-lee']]);
    expect(screen.queryByRole('row', { name: /Lee Marsh/ })).toBeNull();
    expect(screen.getByRole('row', { name: /Kim Osei/ })).toBeInTheDocument();
    // The button went with its row.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Who left templates' })).toHaveFocus());

    ask = await askFor(u, 'Kim Osei');
    expect(ask).toHaveTextContent('The template Kim Osei kept for themselves is deleted for good');
  });

  it('says why a delete was refused, and shows who is still to clear', async () => {
    const u = userEvent.setup();
    mock.get.mockResolvedValueOnce([lee]).mockResolvedValue([]);
    mock.del.mockRejectedValue(
      new ApiProblem(422, {
        status: 422,
        code: 'narrative-template.still-writes',
        title: 'Refused',
        detail: 'This person can still write reports, so their narrative templates are theirs to delete.',
      }),
    );
    show();

    await u.click(within(await askFor(u, 'Lee Marsh')).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText(/This person can still write reports/)).toBeInTheDocument();
    expect(await screen.findByText('No former administrator has left templates.')).toBeInTheDocument();
    expect(screen.queryByText(/are deleted\.$/)).toBeNull();
  });

  it('says that the list is an old one when it could not be read after a delete', async () => {
    const u = userEvent.setup();
    mock.get.mockResolvedValueOnce([lee]).mockRejectedValue(
      new ApiProblem(503, { status: 503, code: 'audit-unavailable', title: 'Unavailable' }),
    );
    show();

    await u.click(within(await askFor(u, 'Lee Marsh')).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('The narrative templates Lee Marsh kept are deleted.')).toBeInTheDocument();
    expect(await screen.findByText('The list below could not be read again')).toBeInTheDocument();
    expect(screen.getByRole('row', { name: /Lee Marsh/ })).toBeInTheDocument();

    // Read again, it says so no longer.
    mock.get.mockReset().mockResolvedValue([]);
    await u.click(within(await askFor(u, 'Lee Marsh')).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('No former administrator has left templates.')).toBeInTheDocument();
    expect(screen.queryByText('The list below could not be read again')).toBeNull();
  });

  it('says when the list could not be read', async () => {
    mock.get.mockRejectedValue(new ApiProblem(503, { status: 503, code: 'audit-unavailable', title: 'Unavailable' }));
    show();
    expect(await screen.findByText(/Could not load the list/)).toBeInTheDocument();
  });
});
