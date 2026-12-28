// Roadmap 3.11 PR 8, D26 and D27: the Theme and Density controls set this device and, unless told otherwise, the user's
// default on the server; the user's default is handed to theme/preferences.ts, whose own tests say which comes first; and a
// default that could not be saved is said and can be saved again.
import { onlineManager, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import { ApiProblem } from '../api/problems';
import type { MySettingChange, MySettings } from '../api/mySettings';
import { useSaveMySettings } from '../api/useSaveMySettings';
import { mySettingsOf } from '../test/mySettings';

const mock = vi.hoisted(() => ({
  read: vi.fn<() => Promise<MySettings>>(),
  save: vi.fn<(changes: MySettingChange[]) => Promise<MySettings>>(),
  setTheme: vi.fn(),
  setDensity: vi.fn(),
  setDefaults: vi.fn(),
}));
vi.mock('../api/mySettings', async (original) => ({
  ...(await original<typeof import('../api/mySettings')>()),
  mySettingsQuery: { queryKey: ['me', 'settings'], queryFn: () => mock.read() },
  setMySettings: (changes: MySettingChange[]) => mock.save(changes),
}));
vi.mock('../theme/preferences', () => ({
  usePreferences: () => ({ theme: 'system', density: 'auto' }),
  setTheme: mock.setTheme,
  setDensity: mock.setDensity,
  setDefaults: mock.setDefaults,
}));

const { DisplayPreferences, useDisplayDefaults } = await import('./DisplayPreferences');

const mine = (theme = 'system', density = 'auto', canSave = true): MySettings =>
  mySettingsOf(
    { ...(theme !== 'system' && { Theme: theme }), ...(density !== 'auto' && { Density: density }) },
    canSave,
  );

/** The shell, whose navigation is not on the page while the drawer is closed. */
function Shell({ drawerOpen }: { drawerOpen: boolean }) {
  const display = useDisplayDefaults();
  return drawerOpen ? <DisplayPreferences display={display} /> : null;
}

function show(drawerOpen = true, page: ReactNode = null) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const tree = (open: boolean) => (
    <QueryClientProvider client={client}>
      <Shell drawerOpen={open} />
      {page}
    </QueryClientProvider>
  );
  const view = render(tree(drawerOpen));
  return { ...view, drawer: (open: boolean) => view.rerender(tree(open)) };
}

const user = userEvent.setup();
async function choose(field: 'Theme' | 'Density', option: string) {
  await user.click(screen.getByRole('button', { name: new RegExp(field) }));
  await user.click(await screen.findByRole('option', { name: option }));
}

const refused = () => new ApiProblem(503, { status: 503, title: 'Unavailable', detail: 'Try again in a minute.' });

beforeEach(() => {
  Object.values(mock).forEach((f) => f.mockReset());
  mock.read.mockResolvedValue(mine());
  mock.save.mockResolvedValue(mine('dark'));
});

describe('display preferences', () => {
  it("puts the user's defaults in use, the drawer closed or not", async () => {
    mock.read.mockResolvedValue(mine('dark', 'compact'));
    show(false);
    await waitFor(() => expect(mock.setDefaults).toHaveBeenCalledWith('dark', 'compact'));
  });

  it('sets this device and saves only the setting that was chosen as the default', async () => {
    const { container } = show();
    await waitFor(() => expect(mock.setDefaults).toHaveBeenCalledWith('system', 'auto'));

    await choose('Theme', 'Dark');
    expect(mock.setTheme).toHaveBeenCalledWith('dark');
    expect(mock.save.mock.calls).toEqual([[[{ key: 'Theme', value: 'dark' }]]]);
    await waitFor(() => expect(mock.setDefaults).toHaveBeenLastCalledWith('dark', 'auto'));

    await choose('Density', 'Touch');
    expect(mock.setDensity).toHaveBeenCalledWith('comfortable');
    await waitFor(() => expect(mock.save).toHaveBeenLastCalledWith([{ key: 'Density', value: 'comfortable' }]));
    expect(screen.queryByText('Not saved as your default')).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('sets this device alone when the user says so', async () => {
    show();
    const only = screen.getByRole('checkbox', { name: 'Only on this device' });
    expect(only).not.toBeChecked();
    await user.click(only);
    await choose('Theme', 'Dark');
    expect(mock.setTheme).toHaveBeenCalledWith('dark');
    expect(mock.save).not.toHaveBeenCalled();
  });

  it('keeps a choice of the shared demo account on this device, and says so', async () => {
    mock.read.mockResolvedValue(mine('system', 'auto', false));
    const { container } = show();
    expect(await screen.findByText(/This demo account is shared/)).toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
    await choose('Theme', 'Dark');
    expect(mock.setTheme).toHaveBeenCalledWith('dark');
    expect(mock.save).not.toHaveBeenCalled();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says when a default was not saved, still after the drawer was closed, and saves it again', async () => {
    mock.save.mockRejectedValueOnce(refused());
    const { container, drawer } = show();
    await choose('Theme', 'Dark');
    expect(await screen.findByText('Not saved as your default')).toBeInTheDocument();
    expect(screen.getByText('It is changed on this device. Try again in a minute.')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    drawer(false);
    drawer(true);
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(mock.save).toHaveBeenLastCalledWith([{ key: 'Theme', value: 'dark' }]);
    await waitFor(() => expect(screen.queryByText('Not saved as your default')).not.toBeInTheDocument());
    // The button is gone with the message: the keyboard stays at the controls, and the outcome is read out.
    expect(screen.getByRole('group', { name: 'Display' })).toHaveFocus();
    expect(screen.getByRole('status')).toHaveTextContent('Saved as your default.');

    await choose('Theme', 'Light');
    expect(screen.getByRole('status')).toBeEmptyDOMElement();
  });

  it('says so at once when the browser is offline, and again when a second try fails the same way', async () => {
    mock.save.mockRejectedValue(new TypeError('Failed to fetch'));
    onlineManager.setOnline(false);
    try {
      show();
      await choose('Theme', 'Dark');
      expect(await screen.findByText(/The server could not be reached/)).toBeInTheDocument();
      const again = screen.getByRole('button', { name: 'Try again' });
      await user.click(again);
      // The message has the words it had, which a screen reader would not read again.
      expect(await screen.findByText('Still not saved as your default.')).toBeInTheDocument();
      expect(again).toHaveFocus();
    } finally {
      onlineManager.setOnline(true);
    }
  });

  it('says that another device changed the default, in words that fit a page with nothing to reload', async () => {
    mock.save.mockRejectedValue(
      new ApiProblem(409, {
        status: 409,
        code: 'concurrency',
        title: 'Changed',
        detail: 'Reload it to see the changes.',
      }),
    );
    show();
    await choose('Theme', 'Dark');
    expect(
      await screen.findByText(/Another device of yours changed your default at the same moment/),
    ).toBeInTheDocument();
    expect(screen.queryByText(/Reload/)).not.toBeInTheDocument();
  });

  it('saves one choice after another, so the last one made is the last one kept', async () => {
    let answerFirst: (saved: MySettings) => void = () => {};
    mock.save
      .mockReturnValueOnce(new Promise((resolve) => (answerFirst = resolve)))
      .mockResolvedValueOnce(mine('light'));
    show();
    await choose('Theme', 'Dark');
    await choose('Theme', 'Light');
    expect(mock.setTheme).toHaveBeenLastCalledWith('light');
    expect(mock.save.mock.calls).toEqual([[[{ key: 'Theme', value: 'dark' }]]]);

    answerFirst(mine('dark'));
    await waitFor(() => expect(mock.save).toHaveBeenLastCalledWith([{ key: 'Theme', value: 'light' }]));
    await waitFor(() => expect(mock.setDefaults).toHaveBeenLastCalledWith('light', 'auto'));
  });

  it('saves again every default that was not saved, the last choice of each', async () => {
    mock.save.mockRejectedValueOnce(new TypeError('Failed to fetch')).mockRejectedValueOnce(refused());
    show();
    await choose('Theme', 'Dark');
    expect(await screen.findByText(/The server could not be reached/)).toBeInTheDocument();
    await choose('Density', 'Compact');
    await screen.findByText(/Try again in a minute/);
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(mock.save).toHaveBeenLastCalledWith([
      { key: 'Theme', value: 'dark' },
      { key: 'Density', value: 'compact' },
    ]);
    await waitFor(() => expect(screen.queryByText('Not saved as your default')).not.toBeInTheDocument());
  });

  it('forgets a default that was not saved once the setting is chosen for this device alone', async () => {
    mock.save.mockRejectedValueOnce(refused());
    show();
    await choose('Theme', 'Dark');
    await screen.findByText('Not saved as your default');
    await user.click(screen.getByRole('checkbox', { name: 'Only on this device' }));
    await choose('Theme', 'Light');
    expect(screen.queryByText('Not saved as your default')).not.toBeInTheDocument();
    expect(mock.save).toHaveBeenCalledTimes(1);
  });

  // PR 9a: My settings sets the same defaults, on a page beside these controls.
  it('forgets a default that was not saved once another is saved elsewhere on the page', async () => {
    function MySettingsPage() {
      const save = useSaveMySettings();
      return (
        <>
          <button onClick={() => save.mutate([{ key: 'Density', value: 'compact' }])}>density</button>
          <button onClick={() => save.mutate([{ key: 'Theme', value: 'light' }])}>theme</button>
        </>
      );
    }
    mock.save.mockRejectedValueOnce(refused());
    show(true, <MySettingsPage />);
    await choose('Theme', 'Dark');
    await screen.findByText('Not saved as your default');

    // Another setting's save leaves it to be saved; the same setting's settles it.
    await user.click(screen.getByRole('button', { name: 'density' }));
    await waitFor(() => expect(mock.save).toHaveBeenCalledTimes(2));
    expect(screen.getByText('Not saved as your default')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'theme' }));
    await waitFor(() => expect(screen.queryByText('Not saved as your default')).not.toBeInTheDocument());
  });

  it('works on this device when the defaults cannot be read', async () => {
    mock.read.mockRejectedValue(refused());
    mock.save.mockRejectedValue(refused());
    show();
    await waitFor(() => expect(mock.read).toHaveBeenCalled());
    await choose('Theme', 'Dark');
    expect(mock.setTheme).toHaveBeenCalledWith('dark');
    await screen.findByText('Not saved as your default');
    // The defaults this browser knew stay in use.
    expect(mock.setDefaults).not.toHaveBeenCalled();
  });

  it('offers the shared demo account no second try, when it chose before the server had said it keeps nothing', async () => {
    mock.read.mockRejectedValueOnce(refused()).mockResolvedValue(mine('system', 'auto', false));
    mock.save.mockRejectedValue(refused());
    show();
    await waitFor(() => expect(mock.read).toHaveBeenCalled());
    await choose('Theme', 'Dark');
    expect(await screen.findByText(/This demo account is shared/)).toBeInTheDocument();
    expect(mock.save).toHaveBeenCalledTimes(1);
    expect(screen.queryByText('Not saved as your default')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });
});
