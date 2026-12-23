// Where a user starts (roadmap 3.11 PR 11): which screen each value means for what they hold, what they are offered, and where the
// start route sends them, their settings unreadable included.
import { QueryClient } from '@tanstack/react-query';
import { isRedirect } from '@tanstack/react-router';
import { vi } from 'vitest';
import type { MySettings } from '../api/mySettings';
import type { CurrentUser } from '../auth/session';
import { mySettingsOf } from '../test/mySettings';

const mock = vi.hoisted(() => ({ read: vi.fn<() => Promise<MySettings>>() }));
vi.mock('../api/mySettings', async (original) => ({
  ...(await original<typeof import('../api/mySettings')>()),
  mySettingsQuery: { queryKey: ['me', 'settings'], queryFn: () => mock.read(), staleTime: 300_000 },
}));

const { screenOf, startBeforeLoad, startingScreenOptions, startLabel } = await import('./startingScreen');

const user = (...permissions: string[]) =>
  ({ userId: 'u', permissions, roles: [], switchedOffModules: [] }) as unknown as CurrentUser;

async function startOf(signedIn: CurrentUser) {
  // The app reads again by default, and a locked session's read waits for good (main.tsx, retryQuery).
  const client = new QueryClient({ defaultOptions: { queries: { retry: 2, retryDelay: 1 } } });
  const thrown: unknown = await startBeforeLoad(client, signedIn).catch((e: unknown) => e);
  if (!isRedirect(thrown)) throw new Error('no redirect');
  return thrown.options;
}

beforeEach(() => {
  mock.read.mockReset().mockResolvedValue(mySettingsOf());
});

describe('screenOf', () => {
  it('means the first list in the menu’s order that the user can read', () => {
    expect(screenOf(user('records.read', 'incident.read', 'name.read'), 'FirstList')?.to).toBe('/incidents');
    expect(screenOf(user('records.read', 'warrant.read', 'name.read'), 'FirstList')?.to).toBe('/names');
    expect(screenOf(user('records.read'), 'FirstList')).toBeUndefined();
  });

  it('opens Home and Search only to who may read records, and nothing for a value it does not know', () => {
    expect(screenOf(user('records.read'), 'Home')?.to).toBe('/');
    expect(screenOf(user('records.read'), 'Search')?.to).toBe('/search');
    expect(screenOf(user('admin.org'), 'Home')).toBeUndefined();
    expect(screenOf(user('records.read'), 'Elsewhere')).toBeUndefined();
    expect(screenOf(null, 'Home')).toBeUndefined();
  });
});

describe('startingScreenOptions', () => {
  it('names the list, and leaves out what the user can’t open', () => {
    expect(startingScreenOptions(user('records.read', 'name.read')).map((o) => o.label)).toEqual([
      'Home',
      'First list you can read (Names)',
      'Search',
    ]);
    expect(startingScreenOptions(user('admin.org'))).toEqual([]);
  });
});

describe('startLabel', () => {
  it('names the screen the user starts on, where they have no home page the first of their menu', () => {
    expect(startLabel(user('records.read', 'name.read'), 'Home')).toBe('Home');
    expect(startLabel(user('records.read', 'name.read'), 'FirstList')).toBe('Names');
    expect(startLabel(user('evidence.read'), 'Home')).toBe('Evidence');
  });
});

describe('startBeforeLoad', () => {
  it('sends the user to the starting screen in use, in place of the start route', async () => {
    mock.read.mockResolvedValue(mySettingsOf({ StartingScreen: { value: 'Search', source: 'Role' } }));
    expect(await startOf(user('records.read'))).toMatchObject({ to: '/search', replace: true });
  });

  it('sends them Home where they can’t open it, and where their settings can’t be read, asking once', async () => {
    mock.read.mockResolvedValue(mySettingsOf({ StartingScreen: 'FirstList' }));
    expect(await startOf(user('records.read'))).toMatchObject({ to: '/', replace: true });

    mock.read.mockReset().mockRejectedValue(new Error('locked'));
    expect(await startOf(user('records.read'))).toMatchObject({ to: '/', replace: true });
    expect(mock.read).toHaveBeenCalledTimes(1);
  });
});
