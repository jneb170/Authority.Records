// The shifts screen mounted with the API replaced: what it lists, what it sends (times as HH:mm, the version a change began
// with), a shift crossing midnight, and refusals shown as the server words them.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { Shift } from './api';

const mock = vi.hoisted(() => ({
  list: vi.fn<() => Promise<Shift[]>>(),
  create: vi.fn(),
  update: vi.fn(),
  deactivate: vi.fn(),
  reactivate: vi.fn(),
  permissions: [] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  shiftsQuery: { queryKey: ['admin', 'shifts'], queryFn: () => mock.list() },
  createShift: (...args: unknown[]) => mock.create(...args) as unknown,
  updateShift: (...args: unknown[]) => mock.update(...args) as unknown,
  deactivateShift: (...args: unknown[]) => mock.deactivate(...args) as unknown,
  reactivateShift: (...args: unknown[]) => mock.reactivate(...args) as unknown,
}));

const { ShiftsScreen } = await import('./ShiftsScreen');

const shift = (id: string, name: string, startsAt: string, endsAt: string, over: Partial<Shift> = {}): Shift => ({
  id,
  name,
  startsAt,
  endsAt,
  crossesMidnight: endsAt < startsAt,
  isActive: true,
  version: 3,
  ...over,
});

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ShiftsScreen />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  mock.permissions = ['admin.org', 'config.read'];
  mock.list
    .mockReset()
    .mockResolvedValue([
      shift('s1', 'Days', '07:00:00', '15:00:00'),
      shift('s2', 'Nights', '22:00:00', '06:00:00'),
      shift('s3', 'Old', '08:00:00', '16:00:00', { isActive: false }),
    ]);
  mock.create.mockReset().mockResolvedValue({ id: 'new' });
  mock.update.mockReset().mockResolvedValue({ version: 4 });
  mock.deactivate.mockReset().mockResolvedValue(undefined);
  mock.reactivate.mockReset().mockResolvedValue(undefined);
});

describe('the shifts screen', () => {
  it('lists each shift with its times and state, one crossing midnight said so, and passes axe', async () => {
    const { container } = show();
    const list = await screen.findByRole('list', { name: 'Shifts' });
    const [days, nights, old] = within(list).getAllByRole('listitem') as HTMLElement[];
    expect(within(days as HTMLElement).getByRole('heading', { name: 'Days' })).toBeInTheDocument();
    expect(days).toHaveTextContent('Active · 07:00 to 15:00');
    expect(nights).toHaveTextContent('Active · 22:00 to 06:00 the next day');
    expect(old).toHaveTextContent('Inactive · 08:00 to 16:00');
    expect(within(old as HTMLElement).getByRole('button', { name: 'Reactivate Old' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('sends a new shift with its times as HH:mm, and says when it ends the next day', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'New shift' }));
    const dialog = await screen.findByRole('dialog', { name: 'New shift' });
    await u.type(within(dialog).getByRole('textbox', { name: /^Name/ }), ' Evenings ');
    await u.type(within(dialog).getByRole('textbox', { name: /^Starts at/ }), '15:00');
    await u.type(within(dialog).getByRole('textbox', { name: /^Ends at/ }), '1:30');
    expect(within(dialog).getByText('Before the start: the shift ends the next day.')).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.create).toHaveBeenCalledWith({ name: 'Evenings', startsAt: '15:00', endsAt: '01:30' }));
    expect(await screen.findByText('Evenings is saved.')).toBeInTheDocument();
  });

  it('checks the times before sending anything', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'New shift' }));
    const dialog = await screen.findByRole('dialog', { name: 'New shift' });
    await u.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Odd');
    await u.type(within(dialog).getByRole('textbox', { name: /^Starts at/ }), '25:00');
    await u.type(within(dialog).getByRole('textbox', { name: /^Ends at/ }), '25:00');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findAllByText('Enter a time as HH:mm, 00:00 to 23:59.')).toHaveLength(2);
    expect(mock.create).not.toHaveBeenCalled();
  });

  it('sends a change with the version it began with, and puts the server’s refusal of a time on its field', async () => {
    mock.update.mockRejectedValue(
      new ApiProblem(400, { title: 'Validation', status: 400, code: 'validation', errors: { endsAt: ['Give endsAt as HH:mm.'] } }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Change Nights' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change "Nights"' });
    const ends = within(dialog).getByRole('textbox', { name: /^Ends at/ });
    expect(ends).toHaveValue('06:00');
    await u.clear(ends);
    await u.type(ends, '07:00');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenCalledWith('s2', { name: 'Nights', startsAt: '22:00', endsAt: '07:00', expectedVersion: 3 }),
    );
    expect(await within(dialog).findByText('Give endsAt as HH:mm.')).toBeInTheDocument();
    expect(ends).toHaveAttribute('aria-invalid', 'true');
  });

  it('offers the newest version after a refusal for a shift changed meanwhile, and saves from it', async () => {
    const meanwhile = 'Someone else changed this shift at the same time. Reload the shifts and try again.';
    mock.update
      .mockRejectedValueOnce(new ApiProblem(422, { title: 'Refused', status: 422, code: 'refused', detail: meanwhile }))
      .mockResolvedValueOnce({ version: 5 });
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Change Nights' }));
    const dialog = await screen.findByRole('dialog', { name: 'Change "Nights"' });
    // Someone else moves the end to 05:00 (version 4) while this dialog is open.
    mock.list.mockResolvedValue([shift('s2', 'Nights', '22:00:00', '05:00:00', { version: 4 })]);
    const ends = within(dialog).getByRole('textbox', { name: /^Ends at/ });
    await u.clear(ends);
    await u.type(ends, '07:00');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText(meanwhile)).toBeInTheDocument();
    // Saving again would send the same version and be refused again: the dialog offers the newest one instead.
    await u.click(await within(dialog).findByRole('button', { name: 'Show the newest version' }));
    expect(ends).toHaveValue('05:00');
    expect(within(dialog).getByRole('textbox', { name: /^Name/ })).toHaveFocus();
    expect(within(dialog).queryByText(meanwhile)).toBeNull();
    await u.clear(ends);
    await u.type(ends, '07:00');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenLastCalledWith('s2', { name: 'Nights', startsAt: '22:00', endsAt: '07:00', expectedVersion: 4 }),
    );
  });

  it('moves the focus to the first field in error when the times are refused before sending', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'New shift' }));
    const dialog = await screen.findByRole('dialog', { name: 'New shift' });
    await u.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Swing');
    await u.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(within(dialog).getByRole('textbox', { name: /^Starts at/ })).toHaveFocus());
    expect(mock.create).not.toHaveBeenCalled();
  });

  it('shows the refusal to deactivate a shift people are assigned to as the server words it', async () => {
    mock.deactivate.mockRejectedValue(
      new ApiProblem(422, { title: 'Refused', status: 422, code: 'shift.assigned', detail: 'End or cancel the assignments on this shift first.' }),
    );
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Deactivate Days' }));
    expect(await screen.findByText('Could not deactivate Days')).toBeInTheDocument();
    expect(screen.getByText('End or cancel the assignments on this shift first.')).toBeInTheDocument();
    expect(mock.deactivate).toHaveBeenCalledWith('s1');
  });

  it('reactivates a shift', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: 'Reactivate Old' }));
    await waitFor(() => expect(mock.reactivate).toHaveBeenCalledWith('s3'));
    expect(await screen.findByText('Old is active again.')).toBeInTheDocument();
  });

  it('offers nothing and reads nothing without admin.org', async () => {
    mock.permissions = ['config.read'];
    show();
    expect(await screen.findByText("Your role cannot manage the agency's shifts.")).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'New shift' })).toBeNull();
    expect(mock.list).not.toHaveBeenCalled();
  });
});
