// Where a user starts (roadmap 3.11 PR 11, D20): after signing in, or changing agency, with no page asked for. The value is
// theirs, their role's, their agency's or the product's, and the server says which is in use (GET /me/settings): it passes over a
// screen they can't open. It only ever picks among the screens the menu already gives them.
import type { QueryClient } from '@tanstack/react-query';
import { redirect } from '@tanstack/react-router';
import { mySettingsQuery, mySettingValue, myStartingScreenKey } from '../api/mySettings';
import type { CurrentUser } from '../auth/session';
import { landingEntry } from './areas';
import { entryAllowed, navigation, type NavEntry } from './navigation';

/** The setting's values (`StartingScreens`, ConfigurationKeys.cs). */
export type StartingScreen = 'Home' | 'FirstList' | 'Search';

/** The screen of this app that a starting screen means for the user, or undefined when they can't open it. */
export function screenOf(user: CurrentUser | null | undefined, value: string | null): NavEntry | undefined {
  if (!user) return undefined;
  const entries = navigation.flatMap((section) => section.entries).filter((e) => entryAllowed(e, user.permissions));
  if (value === 'Home') return entries.find((e) => e.to === '/');
  if (value === 'Search') return entries.find((e) => e.to === '/search');
  if (value === 'FirstList') return entries.find((e) => e.recordList);
  return undefined;
}

/** The starting screens the user can choose from: those they can open, the first list by its name. */
export function startingScreenOptions(user: CurrentUser): { id: StartingScreen; label: string }[] {
  const all: { id: StartingScreen; label: (screen: NavEntry) => string }[] = [
    { id: 'Home', label: () => 'Home' },
    { id: 'FirstList', label: (screen) => `First list you can read (${screen.label})` },
    { id: 'Search', label: () => 'Search' },
  ];
  return all.flatMap(({ id, label }) => {
    const screen = screenOf(user, id);
    return screen ? [{ id, label: label(screen) }] : [];
  });
}

/**
 * The name of the screen the user starts on where `value` is in use. Home for somebody without a home page is the first screen
 * of their menu (`homeBeforeLoad`), and so is the default for them.
 */
export function startLabel(user: CurrentUser, value: string | null): string {
  return (screenOf(user, value) ?? landingEntry(user))?.label ?? 'Home';
}

/**
 * The start route's `beforeLoad`: on to the user's starting screen, in place of `/start` in the history. Home decides for a user
 * who can open none of the three (`homeBeforeLoad`, layout/areas.ts), and is where they go when their settings can't be read: a
 * preference never keeps anybody from starting. The read is not tried again, since a session that is locked would keep it waiting
 * with no page behind the lock screen (`retryQuery`, auth/activeAgency.ts).
 */
export async function startBeforeLoad(queryClient: QueryClient, user: CurrentUser): Promise<never> {
  const mine = await queryClient.fetchQuery({ ...mySettingsQuery, retry: false }).catch(() => undefined);
  const screen = mine && screenOf(user, mySettingValue(mine, myStartingScreenKey));
  throw redirect({ to: screen?.to ?? '/', search: {}, replace: true });
}
