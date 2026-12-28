// My settings (roadmap 3.11 PR 9a) mounted with the API replaced: the user's default theme and density beside what this
// device uses, where they start, and their shortcuts: whose they have without one of their own, what a lock and another action's keys do to
// theirs, what is sent (only what changed), and where a refusal lands.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { MySettingChange, MySettings } from '../../api/mySettings';
import type { CurrentUser } from '../../auth/session';
import { unsavedChanges } from '../../components/useUnsavedGuard';
import { mySettingsOf } from '../../test/mySettings';

// jsdom has no matchMedia, which the theme's listener needs when preferences.ts loads.
vi.hoisted(() => {
  window.matchMedia = (() => ({
    matches: false,
    addEventListener: () => {},
    removeEventListener: () => {},
  })) as unknown as typeof window.matchMedia;
});

const mock = vi.hoisted(() => ({
  read: vi.fn<() => Promise<MySettings>>(),
  save: vi.fn<(changes: MySettingChange[]) => Promise<MySettings>>(),
  permissions: [] as string[],
  roles: [] as string[],
}));
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () =>
    ({
      userId: 'me',
      displayName: 'Dana Ortiz',
      permissions: mock.permissions,
      roles: mock.roles,
      roleNames: ['Patrol supervisor', 'Investigations supervisor'],
    }) as unknown as CurrentUser,
}));
vi.mock('../../api/mySettings', async (original) => ({
  ...(await original<typeof import('../../api/mySettings')>()),
  mySettingsQuery: { queryKey: ['me', 'settings'], queryFn: () => mock.read(), staleTime: 300_000 },
  setMySettings: (changes: MySettingChange[]) => mock.save(changes),
}));

const { MySettingsScreen } = await import('./MySettingsScreen');
const { clearDensity, clearTheme, setTheme } = await import('../../theme/preferences');

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(['agency', 'settings'], { hotkeys: {} });
  const view = render(
    <QueryClientProvider client={client}>
      <MySettingsScreen />
    </QueryClientProvider>,
  );
  return { ...view, client };
}

const validation = (errors: Record<string, string[]>) =>
  new ApiProblem(400, { status: 400, code: 'validation', title: 'Validation failed', errors });

const user = userEvent.setup();
const field = (label: string) => screen.findByRole('textbox', { name: label });
const press = (name: string | RegExp) => user.click(screen.getByRole('button', { name }));

beforeEach(() => {
  mock.permissions = ['records.read', 'name.read'];
  mock.roles = [];
  mock.read.mockReset().mockResolvedValue(mySettingsOf());
  mock.save.mockReset().mockResolvedValue(mySettingsOf());
  act(() => {
    clearTheme();
    clearDensity();
  });
});

describe('the default theme and density', () => {
  const group = (name: 'Theme' | 'Density') => screen.findByRole('group', { name });

  async function choose(name: 'Theme' | 'Density', option: string) {
    await user.click(within(await group(name)).getByRole('button', { name: /^Default|Default (theme|density)/ }));
    await user.click(await screen.findByRole('option', { name: option }));
  }

  it('saves the default alone, and says whether this device uses it', async () => {
    mock.save.mockResolvedValue(mySettingsOf({ Theme: 'dark' }));
    const { container } = show();
    expect(within(await group('Theme')).getByText('This device uses your default.')).toBeInTheDocument();

    await choose('Theme', 'Dark');

    expect(mock.save.mock.calls).toEqual([[[{ key: 'Theme', value: 'dark' }]]]);
    expect(await screen.findByText('Your default theme is saved.')).toBeInTheDocument();
    expect(window.localStorage.getItem('ar.theme')).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('leaves a device where something was chosen as it is, until its user goes back to the default', async () => {
    mock.read.mockResolvedValue(mySettingsOf({ Theme: 'dark' }));
    act(() => setTheme('light'));
    const { container } = show();
    const theme = await group('Theme');
    expect(theme).toHaveTextContent('You chose Light on this device, so it is used here and not your default, Dark.');
    // Only the theme was chosen here.
    expect(within(await group('Density')).queryByRole('button', { name: /on this device/ })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    await press('Use my default on this device (theme)');

    expect(window.localStorage.getItem('ar.theme')).toBeNull();
    expect(theme).toHaveTextContent('This device uses your default.');
    expect(theme).toHaveTextContent('This device uses your default theme now: Dark.');
    // The button went with the choice: the keyboard stays at the setting.
    expect(theme).toHaveFocus();
    expect(mock.save).not.toHaveBeenCalled();
  });

  it('says so when a default is not saved, and shows the one that stands', async () => {
    mock.save.mockRejectedValue(new ApiProblem(503, { status: 503, title: 'Unavailable' }));
    show();
    await choose('Density', 'Compact');
    expect(await screen.findByText(/Could not save your default density/)).toBeInTheDocument();
    expect(within(await group('Density')).getByRole('button', { name: /Automatic/ })).toBeInTheDocument();
    expect(screen.queryByText('Your default density is saved.')).not.toBeInTheDocument();
  });
});

describe('the keyboard shortcuts', () => {
  it('shows whose shortcut the user has without one of their own', async () => {
    mock.read.mockResolvedValue(
      mySettingsOf({
        HotkeyNew: { value: 'Alt+G', source: 'Agency', inheritedValue: 'Alt+G', inheritedSource: 'Agency' },
        HotkeyModify: { value: 'F4', source: 'Region', inheritedValue: 'F4', inheritedSource: 'Region' },
        HotkeySave: 'Ctrl+Shift+S',
      }),
    );
    const { container } = show();
    expect(await field('Save')).toHaveValue('Ctrl+Shift+S');
    expect(await field('New')).toHaveValue('');
    expect(await field('New')).toHaveAccessibleDescription(/Agency shortcut: Alt G/);
    expect(await field('Modify')).toHaveAccessibleDescription(/Region shortcut: F4/);
    expect(await field('Save')).toHaveAccessibleDescription(/Standard shortcut: Alt S/);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('sends only what changed, null for one that was emptied, and reads the shortcuts in use again', async () => {
    mock.read.mockResolvedValue(mySettingsOf({ HotkeySave: 'Ctrl+Shift+S', HotkeyRelease: 'Alt+Q' }));
    mock.save.mockResolvedValue(mySettingsOf({ HotkeyNew: 'Alt+M', HotkeyRelease: 'Alt+Q' }));
    const { client } = show();
    await user.type(await field('New'), ' alt+m ');
    await press(/Clear Save shortcut/);
    expect(mock.save).not.toHaveBeenCalled(); // nothing is saved until Save shortcuts
    expect(unsavedChanges.any()).toBe(true);

    await press('Save shortcuts');

    expect(await screen.findByText('Your shortcuts are saved.')).toBeInTheDocument();
    expect(mock.save.mock.calls).toEqual([
      [
        [
          { key: 'HotkeyNew', value: 'alt+m' },
          { key: 'HotkeySave', value: null },
        ],
      ],
    ]);
    // As the server keeps it.
    expect(await field('New')).toHaveValue('Alt+M');
    expect(await field('Save')).toHaveValue('');
    expect(client.getQueryState(['agency', 'settings'])?.isInvalidated).toBe(true);
    expect(unsavedChanges.any()).toBe(false);
  });

  it('has nothing to send when nothing changed', async () => {
    show();
    await user.type(await field('Save'), '  ');
    await press('Save shortcuts');
    expect(await screen.findByText(/Nothing has changed/)).toBeInTheDocument();
    expect(mock.save).not.toHaveBeenCalled();
  });

  it('puts each refusal on the field it is about, keeps what was typed and goes to the first', async () => {
    mock.save.mockRejectedValue(
      validation({ 'Settings[1].Value': ['Alt+N is already used for New. Choose another shortcut.'] }),
    );
    show();
    await user.type(await field('Modify'), 'Alt+M');
    await user.type(await field('Save'), 'Alt+N');
    await press('Save shortcuts');

    expect(await screen.findByText(/Alt\+N is already used for New/)).toBeInTheDocument();
    expect(await field('Save')).toBeInvalid();
    expect(await field('Save')).toHaveValue('Alt+N');
    await waitFor(async () => expect(await field('Save')).toHaveFocus());
    expect(await field('Modify')).toBeValid();
    expect(await field('Modify')).toHaveValue('Alt+M');
  });

  it('says so when a save fails for another reason', async () => {
    mock.save.mockRejectedValue(new ApiProblem(503, { status: 503, title: 'Unavailable' }));
    show();
    await user.type(await field('Save'), 'Alt+P');
    await press('Save shortcuts');
    expect(await screen.findByText(/Could not save your shortcuts/)).toBeInTheDocument();
    expect(await field('Save')).toHaveValue('Alt+P');
  });

  // D20: a role's value is the agency's to lock, and the person asks the same people about it.
  it.each([['Agency'], ['Role']] as const)('says a lock of the %s layer is the agency’s', async (layer) => {
    mock.read.mockResolvedValue(
      mySettingsOf({
        HotkeySave: { value: 'Alt+G', source: layer, lockedBy: layer, inheritedValue: 'Alt+G', inheritedSource: layer },
      }),
    );
    show();
    expect(await field('Save')).toHaveAccessibleDescription(/^Locked by your agency/);
  });

  // D7 and D20: what PR 9a makes a region's lock do.
  it('shows a locked shortcut as the region has it, with the user’s own kept, and sends nothing for it', async () => {
    const locked = mySettingsOf({
      HotkeySave: {
        value: 'Alt+G',
        source: 'Region',
        lockedBy: 'Region',
        ownValue: 'Alt+P',
        inheritedValue: 'Alt+G',
        inheritedSource: 'Region',
      },
      HotkeyRelease: { value: 'Alt+Q', source: 'Region', lockedBy: 'Region', inheritedValue: 'Alt+Q' },
    });
    mock.read.mockResolvedValue(locked);
    mock.save.mockResolvedValue(locked);
    const { container } = show();
    const save = await field('Save');
    expect(save).toHaveValue('Alt+G');
    expect(save).toHaveAttribute('readonly');
    expect(save).toHaveAccessibleDescription(
      /Locked by your region Your own, Alt P, is kept and comes back when the lock is lifted\./,
    );
    expect(await field('Release')).toHaveAccessibleDescription(/^Locked by your region Stops editing/);
    expect(screen.queryByRole('button', { name: /Clear .*Release/ })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    await user.type(await field('New'), 'Alt+M');
    await press('Save shortcuts');
    expect(mock.save).toHaveBeenLastCalledWith([{ key: 'HotkeyNew', value: 'Alt+M' }]);

    // Theirs may still be taken away by itself, which is all the lock leaves them.
    await press('Clear your own Save shortcut');
    expect(await field('Save')).toHaveValue('Alt+G');
    expect(await field('Save')).toHaveAccessibleDescription(/Your own, Alt P, goes when you save\./);
    await press('Save shortcuts');
    expect(mock.save).toHaveBeenLastCalledWith([{ key: 'HotkeySave', value: null }]);

    // Asked for none of their own, the user is not given one back when the lock is lifted.
    await press('Reset all shortcuts');
    expect(mock.save).toHaveBeenLastCalledWith([{ key: 'HotkeySave', value: null }]);
    expect(await screen.findByText('Your shortcuts are reset.')).toBeInTheDocument();
  });

  // D25: one shortcut for every agency can have the keys of another action in one of them.
  it('says where the user’s own is not used, and what is', async () => {
    mock.read.mockResolvedValue(
      mySettingsOf({
        HotkeySave: {
          value: 'Alt+G',
          source: 'Agency',
          ownValue: 'Alt+P',
          inheritedValue: 'Alt+G',
          inheritedSource: 'Agency',
          keysTakenBy: 'HotkeyModify',
        },
      }),
    );
    const { container } = show();
    expect(await field('Save')).toHaveValue('Alt+P');
    expect(await field('Save')).toHaveAccessibleDescription(
      /Not used in this agency, where Alt P is for Modify\. Here, Save is Alt G\./,
    );
    expect((await axe(container)).violations).toEqual([]);
  });

  // Given the same keys while a lock kept one of the two out of use: the other is the user's own doing, in every agency.
  it('says where the user gave two actions the same keys themselves', async () => {
    const theirs = { ownValue: 'Alt+P', keysTakenBy: null };
    mock.read.mockResolvedValue(
      mySettingsOf({
        HotkeyNew: { ...theirs, keysTakenBy: 'HotkeyModify' },
        HotkeyModify: { ...theirs, value: 'Alt+P', source: 'User' },
      }),
    );
    show();
    expect(await field('New')).toHaveAccessibleDescription(
      /Not used, because you chose Alt P for Modify too\. Here, New is Alt N\./,
    );
  });

  it('has nothing to reset where the user chose nothing', async () => {
    show();
    await field('Save');
    expect(screen.getByRole('button', { name: 'Reset all shortcuts' })).toBeDisabled();
  });
});

// D27: visitors past the hourly number of accounts share one, so it keeps nothing.
it('shows the shared demo account its settings and says why it cannot change them', async () => {
  mock.read.mockResolvedValue(mySettingsOf({}, false));
  const { container } = show();
  expect(await screen.findByText(/shared by several visitors/)).toBeInTheDocument();
  expect(await field('Save')).toHaveAttribute('readonly');
  expect(screen.queryByText(/Type a shortcut such as/)).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /shortcut/ })).not.toBeInTheDocument();
  for (const name of [/Default theme/, /Default density/]) expect(screen.getByRole('button', { name })).toBeDisabled();
  expect((await axe(container)).violations).toEqual([]);
});

it('says so when the settings cannot be loaded', async () => {
  mock.read.mockRejectedValue(new ApiProblem(500, { status: 500, code: 'server-error', title: 'Boom' }));
  show();
  expect(await screen.findByText(/Could not load your settings|Something went wrong/)).toBeInTheDocument();
});

describe('the starting screen', () => {
  const start = () => screen.findByRole('button', { name: /Start on/ });
  const options = async () => {
    await user.click(await start());
    return (await screen.findAllByRole('option')).map((o) => o.textContent);
  };

  it('offers what the agency gives and the screens the user can open, and saves the one chosen', async () => {
    mock.save.mockResolvedValue(mySettingsOf({ StartingScreen: 'FirstList' }));
    const { container } = show();
    expect(await options()).toEqual([
      'What my agency gives me: Home',
      'Home',
      'First list you can read (Names)',
      'Search',
    ]);

    await user.click(screen.getByRole('option', { name: 'First list you can read (Names)' }));

    expect(mock.save.mock.calls).toEqual([[[{ key: 'StartingScreen', value: 'FirstList' }]]]);
    expect(await screen.findByText('Your starting screen is saved.')).toBeInTheDocument();
    expect(await start()).toHaveTextContent('First list you can read (Names)');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('goes back to what the agency gives by taking the user’s own away', async () => {
    mock.read.mockResolvedValue(mySettingsOf({ StartingScreen: 'Search' }));
    show();
    await user.click(await start());
    await user.click(await screen.findByRole('option', { name: 'What my agency gives me: Home' }));
    expect(mock.save.mock.calls).toEqual([[[{ key: 'StartingScreen', value: null }]]]);
  });

  it('leaves out a screen the user can’t open, and says a choice that stopped opening is not used', async () => {
    mock.permissions = ['records.read'];
    mock.read.mockResolvedValue(mySettingsOf({ StartingScreen: { ownValue: 'FirstList' } }));
    show();
    expect(await start()).toHaveTextContent('What my agency gives me: Home');
    expect(screen.getByText(/You chose First list you can read, which you can’t open any more/)).toBeInTheDocument();
    expect(await options()).toEqual(['What my agency gives me: Home', 'Home', 'Search']);
    await user.keyboard('{Escape}');
    // The list shows what is used already, so there is another way to take the choice away. The button goes with it, and the
    // keyboard stays at the setting.
    await press('Clear your own starting screen');
    expect(mock.save.mock.calls).toEqual([[[{ key: 'StartingScreen', value: null }]]]);
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Starting screen' })).toHaveFocus());
  });

  it('shows a lock with the user’s own kept, which can be cleared', async () => {
    mock.read.mockResolvedValue(
      mySettingsOf({
        StartingScreen: { value: 'Search', inheritedValue: 'Search', lockedBy: 'Role', ownValue: 'Home' },
      }),
    );
    const { container } = show();
    expect(await screen.findByText('You start on Search.')).toBeInTheDocument();
    expect(screen.getByText('Your own, Home, is kept and comes back when the lock is lifted.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Start on/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);

    await press('Clear your own starting screen');
    expect(mock.save.mock.calls).toEqual([[[{ key: 'StartingScreen', value: null }]]]);
  });

  it('is not shown to somebody who can open none of the screens', async () => {
    mock.permissions = ['super.jurisdictions'];
    show();
    expect(await screen.findByRole('group', { name: 'Theme' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Starting screen' })).toBeNull();
  });

  it('says so when it is not saved, and shows the one that stands', async () => {
    mock.save.mockRejectedValue(new ApiProblem(503, { status: 503, title: 'Unavailable' }));
    show();
    await user.click(await start());
    await user.click(await screen.findByRole('option', { name: 'Search' }));
    expect(await screen.findByText(/Could not save your starting screen/)).toBeInTheDocument();
    expect(await start()).toHaveTextContent('What my agency gives me: Home');
  });
});

describe('the home page', () => {
  const choice = (label: string | RegExp) => screen.findByRole('button', { name: label });
  const optionsOf = async (label: string | RegExp) => {
    await user.click(await choice(label));
    return (await screen.findAllByRole('option')).map((o) => o.textContent);
  };

  it('offers a choice for each kind of work the user may open, and says what their roles give them', async () => {
    mock.roles = ['Supervisor'];
    mock.permissions = ['records.read', 'incident.write', 'incident.approve', 'nibrs.report', 'reports.run'];
    const { container } = show();

    expect(await optionsOf(/Reports and arrests to review/)).toEqual([
      'What my agency gives me: Shown',
      'Shown',
      'Not shown',
    ]);
    await user.keyboard('{Escape}');
    // The records queues are not a patrol supervisor's job, though the role may open them.
    expect(await choice(/Records queues/)).toHaveTextContent('What my agency gives me: Not shown');
    expect(await choice(/New buttons/)).toHaveTextContent('What my agency gives me: Under what is waiting');
    expect(await choice(/The agency’s numbers/)).toHaveTextContent('What my agency gives me: Three counts');
    // No case queue opens for them, so there is nothing to choose about it.
    expect(screen.queryByRole('button', { name: /Case queues/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('saves the one chosen alone, and goes back to what the agency gives by taking it away', async () => {
    mock.roles = ['Supervisor'];
    mock.permissions = ['records.read', 'incident.approve', 'nibrs.report'];
    mock.save.mockResolvedValue(mySettingsOf({ HomeRecordsWork: 'Shown' }));
    show();

    await user.click(await choice(/Records queues/));
    await user.click(await screen.findByRole('option', { name: 'Shown' }));
    expect(mock.save.mock.calls).toEqual([[[{ key: 'HomeRecordsWork', value: 'Shown' }]]]);
    expect(await screen.findByText('Your home page is saved.')).toBeInTheDocument();
    expect(await choice(/Records queues/)).toHaveTextContent('Shown');

    await user.click(await choice(/Records queues/));
    await user.click(await screen.findByRole('option', { name: 'What my agency gives me: Not shown' }));
    expect(mock.save.mock.calls[1]).toEqual([[{ key: 'HomeRecordsWork', value: null }]]);
  });

  it('says what a role’s or the agency’s value gives, and keeps the user’s own “by my roles” over it', async () => {
    mock.roles = ['Supervisor'];
    mock.permissions = ['records.read', 'incident.approve', 'nibrs.report'];
    mock.read.mockResolvedValue(
      mySettingsOf({
        HomeRecordsWork: { value: 'Automatic', source: 'User', ownValue: 'Automatic', inheritedValue: 'Shown' },
      }),
    );
    show();
    expect(await optionsOf(/Records queues/)).toEqual([
      'What my agency gives me: Shown',
      'By my roles',
      'Shown',
      'Not shown',
    ]);
  });

  it('shows a locked choice as it is, with nothing to change', async () => {
    mock.roles = ['Officer'];
    mock.permissions = ['records.read', 'incident.write'];
    mock.read.mockResolvedValue(
      mySettingsOf({ HomeNewButtons: { value: 'Hidden', inheritedValue: 'Hidden', lockedBy: 'Agency' } }),
    );
    const { container } = show();
    expect(await screen.findByText('New buttons: Not shown.')).toBeInTheDocument();
    expect(screen.getByText('Locked by your agency')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /New buttons/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('is not shown to somebody with no work, buttons or numbers to arrange', async () => {
    show();
    expect(await screen.findByRole('group', { name: 'Theme' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Home page' })).toBeNull();
  });

  it('says so when it is not saved, and shows the one that stands', async () => {
    mock.roles = ['Officer'];
    mock.permissions = ['records.read', 'incident.write'];
    mock.save.mockRejectedValue(new ApiProblem(503, { status: 503, title: 'Unavailable' }));
    show();
    await user.click(await choice(/New buttons/));
    await user.click(await screen.findByRole('option', { name: 'Not shown' }));
    expect(await screen.findByText(/Could not save your home page/)).toBeInTheDocument();
    expect(await choice(/New buttons/)).toHaveTextContent('What my agency gives me: First on the page');
  });
});

describe('the lists', () => {
  const lists = async () => within(await screen.findByRole('region', { name: 'Lists' }));
  const row = async (name: string) => {
    const item = (await lists()).getByText(name).closest('li');
    return within(item as HTMLElement);
  };

  it('offers the lists the user can open, in the menu’s order, and says what each shows', async () => {
    mock.permissions = ['records.read', 'incident.read', 'name.read', 'warrant.read'];
    mock.read.mockResolvedValue(mySettingsOf({ IncidentListColumns: 'lock,created', IncidentListFilter: 'Open' }));
    const { container } = show();
    const items = (await lists()).getAllByRole('listitem').map((li) => li.textContent);
    expect(items).toHaveLength(3);
    expect(items[0]).toMatch(/^IncidentsWithout Lock, Created\. Starts with: Open/);
    expect(items[1]).toMatch(/^NamesEvery column/);
    expect(items[2]).toMatch(/^WarrantsEvery column/);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('saves the columns left out in the list’s order and the filter chosen, in one change', async () => {
    mock.permissions = ['incident.read', 'arrest.read'];
    show();
    await user.click((await row('Incidents')).getByRole('button', { name: 'Change the Incidents list' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Your Incidents list' }));
    await user.click(dialog.getByRole('checkbox', { name: 'Created' }));
    await user.click(dialog.getByRole('checkbox', { name: 'ID' }));
    await user.click(dialog.getByRole('button', { name: /Start with/ }));
    await user.click(await screen.findByRole('option', { name: 'Draft' }));
    mock.save.mockResolvedValue(
      mySettingsOf({ IncidentListColumns: 'recordNumber,created', IncidentListFilter: 'Draft' }),
    );
    await user.click(dialog.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Your Incidents list is saved.')).toBeInTheDocument();
    expect(mock.save.mock.calls).toEqual([
      [
        [
          { key: 'IncidentListColumns', value: 'recordNumber,created' },
          { key: 'IncidentListFilter', value: 'Draft' },
        ],
      ],
    ]);
    expect((await row('Incidents')).getByText('Without ID, Created. Starts with: Draft')).toBeInTheDocument();
  });

  it('leaves out of the dialog a column the user is not shown, and keeps that it was left out', async () => {
    mock.permissions = ['incident.read'];
    mock.read.mockResolvedValue(mySettingsOf({ IncidentListColumns: 'arrests' }));
    show();
    const incidents = await row('Incidents');
    expect(incidents.getByText('Every column')).toBeInTheDocument();
    await user.click(incidents.getByRole('button', { name: 'Change the Incidents list' }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(dialog.queryByRole('checkbox', { name: 'Arrests' })).toBeNull();
    await user.click(dialog.getByRole('checkbox', { name: 'Lock' }));
    await user.click(dialog.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.save).toHaveBeenCalled());
    // The filter was not changed here, so it is not sent: another device may have changed it since.
    expect(mock.save.mock.calls[0]?.[0]).toEqual([{ key: 'IncidentListColumns', value: 'arrests,lock' }]);
  });

  it('leaves another list’s dialog open when the save of a cancelled one lands', async () => {
    mock.permissions = ['incident.read', 'name.read'];
    let land: (saved: ReturnType<typeof mySettingsOf>) => void = () => {};
    mock.save.mockReturnValue(new Promise((resolve) => (land = resolve)));
    show();
    await user.click((await row('Incidents')).getByRole('button', { name: 'Change the Incidents list' }));
    const first = within(await screen.findByRole('dialog', { name: 'Your Incidents list' }));
    await user.click(first.getByRole('checkbox', { name: 'Lock' }));
    await user.click(first.getByRole('button', { name: 'Save' }));
    await user.click(first.getByRole('button', { name: 'Cancel' }));
    await user.click((await row('Names')).getByRole('button', { name: 'Change the Names list' }));
    const second = within(await screen.findByRole('dialog', { name: 'Your Names list' }));
    await user.click(second.getByRole('checkbox', { name: 'Photo' }));
    land(mySettingsOf({ IncidentListColumns: 'lock' }));
    expect(await screen.findByText('Without Lock')).toBeInTheDocument();
    expect(second.getByRole('checkbox', { name: 'Photo' })).not.toBeChecked();
    expect(screen.getByRole('dialog', { name: 'Your Names list' })).toBeInTheDocument();
  });

  it('goes back to the standard list by taking both of the user’s own away', async () => {
    mock.permissions = ['name.read', 'warrant.read'];
    mock.read.mockResolvedValue(mySettingsOf({ WarrantListFilter: 'All', NameListColumns: 'photo' }));
    show();
    await user.click((await row('Warrants')).getByRole('button', { name: 'Use the standard list for Warrants' }));
    expect(await screen.findByText('Warrants is the standard list again.')).toBeInTheDocument();
    // The names list has no starting filter to take away.
    mock.save.mockClear();
    mock.read.mockResolvedValue(mySettingsOf({ NameListColumns: 'photo' }));
    expect((await row('Names')).queryByText(/Starts with/)).toBeNull();
  });

  it('keeps the dialog open with what was chosen when the save is refused', async () => {
    mock.permissions = ['name.read'];
    mock.save.mockRejectedValue(new ApiProblem(503, { status: 503, title: 'Unavailable' }));
    show();
    await user.click((await row('Names')).getByRole('button', { name: 'Change the Names list' }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(dialog.queryByRole('button', { name: /Start with/ })).toBeNull();
    await user.click(dialog.getByRole('checkbox', { name: 'Photo' }));
    await user.click(dialog.getByRole('button', { name: 'Save' }));
    expect(await dialog.findByText(/Could not save your list/)).toBeInTheDocument();
    expect(dialog.getByRole('checkbox', { name: 'Photo' })).not.toBeChecked();
  });

  it('can’t be changed on the shared demo account, and is not shown to somebody with no list', async () => {
    mock.permissions = ['name.read'];
    mock.read.mockResolvedValue(mySettingsOf({}, false));
    const { unmount } = show();
    expect((await row('Names')).getByRole('button', { name: 'Change the Names list' })).toBeDisabled();
    unmount();
    mock.permissions = ['super.jurisdictions'];
    show();
    expect(await screen.findByRole('group', { name: 'Theme' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Lists' })).toBeNull();
  });
});

describe('sign-in', () => {
  const passwordPage = '/account/set-password?returnUrl=%2Fapp%2Fsettings';
  const links = () => [
    screen.getByRole('link', { name: 'Change your password' }).getAttribute('href'),
    screen.getByRole('link', { name: 'Two-step sign-in' }).getAttribute('href'),
  ];

  it('links everyone to their password and two-step sign-in, with no permission', () => {
    mock.permissions = [];
    mock.read.mockReturnValue(new Promise<MySettings>(() => {}));
    show();
    expect(links()).toEqual([passwordPage, '/account/mfa']);
  });

  it('says who is signed in, with every role, which the header cuts short', () => {
    show();
    expect(screen.getByText('Dana Ortiz').closest('p')).toHaveTextContent(
      'Signed in as Dana Ortiz (Patrol supervisor, Investigations supervisor).',
    );
  });

  it('keeps the links where the settings do not load', async () => {
    mock.read.mockRejectedValue(new ApiProblem(500, { status: 500, title: 'Failed' }));
    show();
    await screen.findByRole('alert');
    expect(links()).toEqual([passwordPage, '/account/mfa']);
  });
});
