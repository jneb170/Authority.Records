// The region settings screen with the API replaced: what each card says, that a change is reviewed with the agencies it
// touches before it is saved, that a colleague's change since is shown, and where each refusal goes.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import type { RegionSetting, RegionSettingEffect } from './api';

const mock = vi.hoisted(() => ({
  read: vi.fn<() => Promise<RegionSetting[]>>(),
  preview: vi.fn<(...args: unknown[]) => Promise<RegionSettingEffect>>(),
  set: vi.fn<(...args: unknown[]) => Promise<unknown>>(),
  reset: vi.fn<(...args: unknown[]) => Promise<unknown>>(),
  permissions: [] as string[],
}));

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: mock.permissions, roles: [] }) as unknown as CurrentUser,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  regionSettingsQuery: { queryKey: ['region', 'settings'], queryFn: () => mock.read() },
  previewRegionSetting: (...args: unknown[]) => mock.preview(...args),
  setRegionSetting: (...args: unknown[]) => mock.set(...args),
  resetRegionSetting: (...args: unknown[]) => mock.reset(...args),
}));

const { RegionSettingsScreen } = await import('./RegionSettingsScreen');

const idle: RegionSetting = {
  key: 'SessionIdleLockMinutes',
  area: 'Sign-in and sessions',
  title: 'Idle lock (minutes)',
  description: 'How many minutes without typing lock a session.',
  kind: 'WholeNumber',
  minimum: 5,
  maximum: 30,
  allowedValues: [],
  legalBasis: 'CJIS Security Policy AC-11.',
  defaultValue: '30',
  value: '20',
  locked: true,
  canLock: true,
  lockMeans: 'Limit',
  stricter: 'Lower',
  problem: null,
  agencies: [
    { agencyId: 'a', name: 'Allen PD', use: 'Own', regionValueRefused: false },
    { agencyId: 'b', name: 'Plano PD', use: 'OwnLockedOut', regionValueRefused: false },
  ],
};
const autoLink: RegionSetting = {
  ...idle,
  key: 'AutoLinkNamesOnDefinitiveIdentifier',
  area: 'Names',
  title: 'Link a new person with a matching FBI number',
  kind: 'Choice',
  allowedValues: [
    { code: 'On', label: 'On' },
    { code: 'Off', label: 'Off' },
  ],
  legalBasis: null,
  defaultValue: 'Off',
  value: null,
  locked: false,
  canLock: false,
  lockMeans: 'Fixed',
  stricter: null,
};
const shortcut: RegionSetting = {
  ...autoLink,
  key: 'HotkeyNew',
  area: 'Keyboard shortcuts',
  title: 'Shortcut: New',
  kind: 'KeyCombination',
  allowedValues: [],
  defaultValue: 'Alt+N',
  canLock: true,
};
const effect = (over: Partial<RegionSettingEffect> = {}): RegionSettingEffect => ({
  ownValueStops: [],
  ownValueResumes: [],
  regionValueRefused: [],
  keysAlreadyUsed: [],
  ...over,
});
const refused = (message: string) =>
  new ApiProblem(400, { status: 400, code: 'validation', title: 'Validation failed', errors: { Value: [message] } });

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <RegionSettingsScreen />
    </QueryClientProvider>,
  );
}
const card = async (title: string) =>
  (await screen.findByRole('heading', { level: 3, name: title })).closest('li') as HTMLElement;
const change = async (u: ReturnType<typeof userEvent.setup>, title: string) => {
  await u.click(within(await card(title)).getByRole('button', { name: `Change ${title}` }));
  return screen.findByRole('dialog', { name: `Change ${title}` });
};

beforeEach(() => {
  mock.read.mockReset().mockResolvedValue([shortcut, autoLink, idle]);
  mock.preview.mockReset().mockResolvedValue(effect());
  mock.set.mockReset().mockResolvedValue(undefined);
  mock.reset.mockReset().mockResolvedValue(undefined);
  mock.permissions = ['jurisdiction.settings', 'admin.config'];
});

// A dialog that closes gives the focus back over the next frames (focusAfterDialog). The buttons have the same ids in every
// test, so those frames are waited for while this test's screen is still there to take the focus. Cleared away first, the
// move finds nothing, asks again each frame, and takes the focus from the next test's dialog.
afterEach(async () => {
  for (let frame = 0; frame < 6; frame++) await new Promise((next) => requestAnimationFrame(next));
  cleanup();
});

describe('the region settings screen', () => {
  it('shows each value, its lock and who uses it, and passes axe', async () => {
    const { container } = show();
    const limit = await card(idle.title);
    expect(within(limit).getByText('Limit for every agency')).toBeInTheDocument();
    expect(within(limit).getByText(/2 agencies: 1 uses its own, 1 has its own, kept but not used/)).toBeInTheDocument();
    expect(within(limit).getByText('Plano PD')).toBeInTheDocument();

    const link = await card(autoLink.title);
    expect(within(link).getByText(/no agency can set its own/)).toBeInTheDocument();
    expect(within(link).queryByRole('button', { name: /Reset/ })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Location settings' })).toHaveAttribute('href', '/admin/location-settings');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('reviews a lifted limit by agency name, then saves the value and the lock together', async () => {
    mock.preview.mockResolvedValue(effect({ ownValueResumes: ['Plano PD'] }));
    const u = userEvent.setup();
    show();
    const dialog = await change(u, idle.title);
    expect(within(dialog).getByRole('textbox', { name: /Value for the region/ })).toHaveFocus();
    await u.click(within(dialog).getByRole('checkbox', { name: 'Make it a limit' }));
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));

    expect(await within(dialog).findByRole('heading', { name: 'Check before you save' })).toHaveFocus();
    expect(mock.preview).toHaveBeenCalledWith(idle.key, { value: '20', locked: false });
    expect(within(dialog).getByText(/The limit is lifted/)).toBeInTheDocument();
    expect(within(dialog).getByText('Own value used again:').closest('li')).toHaveTextContent('Plano PD');
    expect(mock.set).not.toHaveBeenCalled();
    expect((await axe(dialog)).violations).toEqual([]);

    await u.click(within(dialog).getByRole('button', { name: 'Save for the region' }));
    await waitFor(() => expect(mock.set).toHaveBeenCalledWith(idle.key, '20', false));
    expect(
      await screen.findByText(/Idle lock \(minutes\) is 20 for the region\. Agencies may set their own\./),
    ).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: `Change ${idle.title}` })).toHaveFocus());
  });

  it('asks for a change first, and says an unlocked default is what agencies already have', async () => {
    const u = userEvent.setup();
    show();
    const dialog = await change(u, shortcut.title);
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    expect(await within(dialog).findByText(/That is the default/)).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /Value for the region/ })).toHaveFocus();
    expect(mock.preview).not.toHaveBeenCalled();
    await u.keyboard('{Escape}');

    const other = await change(u, idle.title);
    await u.click(within(other).getByRole('button', { name: 'Review the change' }));
    expect(await within(other).findByText('Nothing is changed yet.')).toBeInTheDocument();
  });

  it('puts a refused value on its field, at the review and at the save', async () => {
    mock.preview.mockRejectedValueOnce(refused('Idle lock must be from 5 to 30.'));
    const u = userEvent.setup();
    show();
    const dialog = await change(u, shortcut.title);
    const field = () => within(dialog).getByRole('textbox', { name: /Value for the region/ });
    await u.clear(field());
    await u.type(field(), 'Alt+S');
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    await waitFor(() => expect(field()).toHaveAccessibleDescription(/from 5 to 30/));
    expect(field()).toHaveFocus();
    // Read with the field, so not said a second time.
    expect(within(dialog).getByRole('alert')).toBeEmptyDOMElement();

    mock.set.mockRejectedValueOnce(refused('Alt+S is already used for Save.'));
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    await u.click(await within(dialog).findByRole('button', { name: 'Save for the region' }));
    await waitFor(() => expect(field()).toHaveAccessibleDescription(/already used for Save/));
    expect(field()).toHaveValue('Alt+S');
    expect(field()).toHaveFocus();
  });

  it("starts the review from a colleague's change since, and goes on from it after Back", async () => {
    const u = userEvent.setup();
    show();
    const dialog = await change(u, idle.title);
    mock.read.mockResolvedValue([shortcut, autoLink, { ...idle, value: '25', locked: false }]);
    const field = within(dialog).getByRole('textbox', { name: /Value for the region/ });
    await u.clear(field);
    await u.type(field, '15');
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    expect(await within(dialog).findByText('Someone else changed this setting meanwhile')).toBeInTheDocument();
    expect(within(dialog).getByText('The region’s value changes from 25 to 15.')).toBeInTheDocument();

    // 20 and a limit is what the page had: now it is a change again, not "nothing".
    await u.click(within(dialog).getByRole('button', { name: 'Back' }));
    const again = within(dialog).getByRole('textbox', { name: /Value for the region/ });
    await u.clear(again);
    await u.type(again, '20');
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    expect(await within(dialog).findByText('The region’s value changes from 25 to 20.')).toBeInTheDocument();
    expect(within(dialog).queryByText('Someone else changed this setting meanwhile')).not.toBeInTheDocument();
  });

  it('makes the review again when somebody saved at the same moment', async () => {
    mock.set.mockRejectedValueOnce(
      new ApiProblem(409, {
        status: 409,
        code: 'concurrency',
        title: 'Changed by someone else',
        detail: 'The record was changed by another user since you read it. Read it again and reapply your change.',
      }),
    );
    const u = userEvent.setup();
    show();
    const dialog = await change(u, idle.title);
    const field = within(dialog).getByRole('textbox', { name: /Value for the region/ });
    await u.clear(field);
    await u.type(field, '15');
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    await within(dialog).findByText('The region’s value changes from 20 to 15.');
    mock.read.mockResolvedValue([shortcut, autoLink, { ...idle, value: '10' }]);
    await u.click(within(dialog).getByRole('button', { name: 'Save for the region' }));

    expect(await within(dialog).findByText('The region’s value changes from 10 to 15.')).toBeInTheDocument();
    expect(within(dialog).getByRole('alert')).toHaveTextContent(
      /Not saved: someone else saved at the same moment.*made again/,
    );
    expect(within(dialog).queryByText(/reapply your change/)).not.toBeInTheDocument();

    // Back starts from the colleague's 10 too: the 20 the page had is a change again.
    await u.click(within(dialog).getByRole('button', { name: 'Back' }));
    const again = within(dialog).getByRole('textbox', { name: /Value for the region/ });
    await u.clear(again);
    await u.type(again, '20');
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    expect(await within(dialog).findByText('The region’s value changes from 10 to 20.')).toBeInTheDocument();
  });

  it('judges whether anything changes by what the region holds now', async () => {
    const u = userEvent.setup();
    show();
    const dialog = await change(u, idle.title);
    // The page shows 20. A colleague has set 25: keeping 20 is a change.
    mock.read.mockResolvedValue([shortcut, autoLink, { ...idle, value: '25' }]);
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    expect(await within(dialog).findByText('The region’s value changes from 25 to 20.')).toBeInTheDocument();
    expect(within(dialog).getByText('Someone else changed this setting meanwhile')).toBeInTheDocument();

    // And a colleague who has just made the same change left nothing to save.
    await u.click(within(dialog).getByRole('button', { name: 'Back' }));
    mock.read.mockResolvedValue([shortcut, autoLink, idle]);
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    expect(await within(dialog).findByText(/Someone else has just made this change/)).toBeInTheDocument();
    expect(mock.preview).toHaveBeenCalledTimes(1);
  });

  it.each(['the settings', 'the preview'])('says on its own card that a reset could not read %s', async (what) => {
    const u = userEvent.setup();
    show();
    const button = within(await card(idle.title)).getByRole('button', { name: /Reset to the default/ });
    (what === 'the preview' ? mock.preview : mock.read).mockRejectedValueOnce(
      new ApiProblem(500, { status: 500, title: 'Server error' }),
    );
    await u.click(button);
    expect(await within(await card(idle.title)).findByRole('alert')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it("keeps the server's words when what somebody else saved cannot be read again", async () => {
    mock.set.mockRejectedValueOnce(
      new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed', detail: 'Read it again.' }),
    );
    const u = userEvent.setup();
    show();
    const dialog = await change(u, idle.title);
    await u.click(within(dialog).getByRole('checkbox', { name: 'Make it a limit' }));
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    await within(dialog).findByRole('heading', { name: 'Check before you save' });
    mock.read.mockRejectedValue(new Error('offline'));
    await u.click(within(dialog).getByRole('button', { name: 'Save for the region' }));
    expect(await within(dialog).findByText(/Read it again/)).toBeInTheDocument();
    expect(within(dialog).queryByText(/made again/)).not.toBeInTheDocument();
    // The review is out of date: only a new one can be saved.
    expect(within(dialog).queryByRole('button', { name: 'Save for the region' })).not.toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Review the change' })).toBeInTheDocument();
  });

  it('does not save a reset from a review that could not be made again', async () => {
    mock.reset.mockRejectedValueOnce(
      new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed', detail: 'Read it again.' }),
    );
    const u = userEvent.setup();
    show();
    await u.click(within(await card(idle.title)).getByRole('button', { name: /Reset to the default/ }));
    const dialog = await screen.findByRole('dialog');
    mock.read.mockRejectedValue(new Error('offline'));
    await u.click(within(dialog).getByRole('button', { name: 'Save for the region' }));
    expect(await within(dialog).findByText(/Read it again/)).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Save for the region' })).toBeDisabled();
    // The button pressed is turned off: the focus goes to the one that is left.
    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus());
  });

  it('says that the list is out of date when it cannot be read again after a save', async () => {
    const u = userEvent.setup();
    show();
    await u.click(within(await card(idle.title)).getByRole('button', { name: /Reset to the default/ }));
    const dialog = await screen.findByRole('dialog');
    expect(screen.queryByText('The list below could not be read again')).not.toBeInTheDocument();
    mock.read.mockRejectedValue(new Error('offline'));
    await u.click(within(dialog).getByRole('button', { name: 'Save for the region' }));
    expect(await screen.findByText('The list below could not be read again')).toBeInTheDocument();
    expect(await card(idle.title)).toBeInTheDocument();
  });

  it('has nothing left to save when the one who saved at the same moment made the same change', async () => {
    mock.reset.mockRejectedValueOnce(new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed' }));
    const u = userEvent.setup();
    show();
    await u.click(within(await card(idle.title)).getByRole('button', { name: /Reset to the default/ }));
    const dialog = await screen.findByRole('dialog');
    mock.read.mockResolvedValue([shortcut, autoLink, { ...idle, value: null, locked: false }]);
    await u.click(within(dialog).getByRole('button', { name: 'Save for the region' }));
    expect(await screen.findByText(/someone else has just made the same change/)).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(mock.reset).toHaveBeenCalledTimes(1);
  });

  it('says a refusal aloud when Enter was pressed in the field, where the focus already is', async () => {
    const u = userEvent.setup();
    show();
    const dialog = await change(u, idle.title);
    await u.keyboard('{Enter}');
    await waitFor(() => expect(within(dialog).getByRole('alert')).toHaveTextContent('Nothing is changed yet.'));
    expect(within(dialog).getByRole('textbox', { name: /Value for the region/ })).toHaveFocus();
  });

  it('stays open while a save is under way', async () => {
    let finish: (value: unknown) => void = () => {};
    mock.set.mockReturnValueOnce(new Promise((resolve) => (finish = resolve)));
    const u = userEvent.setup();
    show();
    const dialog = await change(u, idle.title);
    await u.click(within(dialog).getByRole('checkbox', { name: 'Make it a limit' }));
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    await u.click(await within(dialog).findByRole('button', { name: 'Save for the region' }));
    expect(within(dialog).getByRole('button', { name: 'Back' })).toBeDisabled();
    await u.keyboard('{Escape}');
    expect(dialog).toBeInTheDocument();
    finish(undefined);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('takes the region’s value away after the same review', async () => {
    mock.preview.mockResolvedValue(effect({ ownValueResumes: ['Plano PD'] }));
    const u = userEvent.setup();
    show();
    await u.click(within(await card(idle.title)).getByRole('button', { name: /Reset to the default/ }));
    const dialog = await screen.findByRole('dialog', { name: `Reset ${idle.title} to the default` });
    expect(within(dialog).getByRole('heading', { name: 'Check before you save' })).toHaveFocus();
    expect(mock.preview).toHaveBeenCalledWith(idle.key, undefined);
    expect(within(dialog).getByText(/The region’s value, 20, is taken away\./)).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Save for the region' }));
    await waitFor(() => expect(mock.reset).toHaveBeenCalledWith(idle.key));
    expect(await screen.findByText(/the region’s value is taken away/)).toBeInTheDocument();
  });

  it('says why a reset is refused', async () => {
    mock.read.mockResolvedValue([{ ...shortcut, value: 'Alt+M' }]);
    mock.reset.mockRejectedValueOnce(refused('Alt+N is already used for Save. Choose another shortcut.'));
    const u = userEvent.setup();
    show();
    await u.click(within(await card(shortcut.title)).getByRole('button', { name: /Reset to the default/ }));
    const dialog = await screen.findByRole('dialog', { name: `Reset ${shortcut.title} to the default` });
    await u.click(within(dialog).getByRole('button', { name: 'Save for the region' }));
    expect(await within(dialog).findByText(/Alt\+N is already used for Save/)).toBeInTheDocument();
  });

  it('names the agencies a lock turns off, those it does not reach, and those with the keys in use', async () => {
    mock.preview.mockResolvedValue(
      effect({
        ownValueStops: ['Allen PD', 'Plano PD'],
        regionValueRefused: ['Hobbs PD'],
        keysAlreadyUsed: ['Frisco PD'],
      }),
    );
    const u = userEvent.setup();
    show();
    const dialog = await change(u, shortcut.title);
    expect(
      within(dialog).getByText(/The same goes for people who chose a shortcut for themselves/),
    ).toBeInTheDocument();
    await u.click(within(dialog).getByRole('checkbox', { name: 'Lock it for every agency' }));
    await u.click(within(dialog).getByRole('button', { name: 'Review the change' }));
    const stops = (await within(dialog).findByText('Own value no longer used:')).closest('li');
    expect(stops).toHaveTextContent('Allen PD, Plano PD. It is kept, not deleted. Tell their administrators first');
    expect(
      within(dialog)
        .getByText(/Not reached by/)
        .closest('li'),
    ).toHaveTextContent('Hobbs PD');
    expect(within(dialog).getByText('Another action already has these keys:').closest('li')).toHaveTextContent(
      'Frisco PD',
    );
  });

  it('says so when the settings cannot be read', async () => {
    mock.read.mockRejectedValue(new ApiProblem(403, { status: 403, code: 'forbidden', title: 'Forbidden' }));
    show();
    expect(await screen.findByText('You do not have permission to do that')).toBeInTheDocument();
  });
});
