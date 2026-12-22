// The "My shortcuts" screen mounted with the API replaced: what it shows (the agency's shortcut beside each field), what it
// sends (empty is the agency's), where a server refusal lands (on its field), and the reset.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { MyHotkeys } from './api';

const mock = vi.hoisted(() => ({ read: vi.fn<() => Promise<MyHotkeys>>(), save: vi.fn() }));

vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  myHotkeysQuery: { queryKey: ['me', 'hotkeys'], queryFn: () => mock.read() },
  setMyHotkeys: (...args: unknown[]) => mock.save(...args) as unknown,
}));

const { HotkeySettingsScreen } = await import('./HotkeySettingsScreen');

const agency = { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' };
const mine = (overrides: Partial<MyHotkeys['overrides']> = {}): MyHotkeys => {
  const o = { new: null, modify: null, save: null, release: null, ...overrides } as MyHotkeys['overrides'];
  return {
    agency,
    overrides: o,
    effective: {
      new: o.new ?? agency.new,
      modify: o.modify ?? agency.modify,
      save: o.save ?? agency.save,
      release: o.release ?? agency.release,
    },
    canSave: true,
  };
};

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <HotkeySettingsScreen />
    </QueryClientProvider>,
  );
}

const validation = (field: string, message: string) =>
  new ApiProblem(400, { status: 400, code: 'validation', title: 'Validation failed', errors: { [field]: [message] } });

beforeEach(() => {
  mock.read.mockReset().mockResolvedValue(mine());
  mock.save.mockReset().mockResolvedValue(mine());
});

describe('HotkeySettingsScreen', () => {
  it('shows the agency shortcut beside each action and has no accessibility violations', async () => {
    const { container } = show();
    expect(await screen.findByLabelText('Save')).toHaveValue('');
    expect(screen.getByText('Agency shortcut: Alt S')).toBeInTheDocument();
    expect(screen.getByText('Agency shortcut: Escape')).toBeInTheDocument();
    expect(screen.getByText(/Type a shortcut such as/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('starts from the user’s own overrides', async () => {
    mock.read.mockResolvedValue(mine({ save: 'Ctrl+Shift+S' }));
    show();
    expect(await screen.findByLabelText('Save')).toHaveValue('Ctrl+Shift+S');
    expect(screen.getByLabelText('New')).toHaveValue('');
  });

  it('sends what was typed, and null for a field left empty', async () => {
    const user = userEvent.setup();
    show();
    await user.type(await screen.findByLabelText('Save'), ' ctrl+shift+s ');
    await user.click(screen.getByRole('button', { name: 'Save shortcuts' }));

    await waitFor(() => expect(mock.save).toHaveBeenCalledTimes(1));
    expect(mock.save).toHaveBeenCalledWith({ new: null, modify: null, save: 'ctrl+shift+s', release: null });
    expect(await screen.findByText('Your shortcuts are saved.')).toBeInTheDocument();
  });

  it('puts a refusal on its field and keeps what was typed', async () => {
    mock.save.mockRejectedValue(validation('Save', 'Alt+N is already used for New. Choose another shortcut.'));
    const user = userEvent.setup();
    show();
    await user.type(await screen.findByLabelText('Save'), 'Alt+N');
    await user.click(screen.getByRole('button', { name: 'Save shortcuts' }));

    expect(await screen.findByText('Alt+N is already used for New. Choose another shortcut.')).toBeInTheDocument();
    expect(screen.getByLabelText('Save')).toHaveValue('Alt+N');
    expect(screen.getByLabelText('Save')).toBeInvalid();
  });

  it('clears one field to the agency’s, and resets them all', async () => {
    mock.read.mockResolvedValue(mine({ save: 'Ctrl+Shift+S', new: 'Alt+M' }));
    const user = userEvent.setup();
    show();
    expect(await screen.findByLabelText('Save')).toHaveValue('Ctrl+Shift+S');

    await user.click(screen.getByRole('button', { name: /Use agency.s Save shortcut/ }));
    expect(screen.getByLabelText('Save')).toHaveValue('');
    expect(screen.getByLabelText('New')).toHaveValue('Alt+M');
    expect(mock.save).not.toHaveBeenCalled(); // nothing is saved until Save shortcuts

    await user.click(screen.getByRole('button', { name: /Reset all to the agency/ }));
    await waitFor(() => expect(mock.save).toHaveBeenCalledWith({ new: null, modify: null, save: null, release: null }));
    expect(screen.getByLabelText('New')).toHaveValue('');
  });

  it('says so when the shortcuts cannot be loaded', async () => {
    mock.read.mockRejectedValue(new ApiProblem(500, { status: 500, code: 'server-error', title: 'Boom' }));
    show();
    expect(await screen.findByText(/Could not load your shortcuts|Something went wrong/)).toBeInTheDocument();
  });

  // Roadmap 3.11, D27: visitors past the hourly number of accounts share one, so it keeps nothing.
  it('shows the shared demo account its shortcuts and says why it cannot change them', async () => {
    mock.read.mockResolvedValue({ ...mine(), canSave: false });
    const { container } = show();
    expect(await screen.findByText(/shared by several visitors/)).toBeInTheDocument();
    expect(screen.getByLabelText('Save')).toHaveAttribute('readonly');
    expect(screen.queryByText(/Type a shortcut such as/)).not.toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });
});
