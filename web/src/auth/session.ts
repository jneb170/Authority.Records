// Who is signed in, and signing in and out, over /api/v1/auth (Modules.Records.UI/Api/AuthApiEndpoints.cs).
import { queryOptions, useQuery, type QueryClient } from '@tanstack/react-query';
import type { AnyRouter, BlockerFn } from '@tanstack/react-router';
import { api, forgetAntiforgeryToken, unwrap } from '../api/client';
import { ApiProblem, ProblemCodes } from '../api/problems';
import type { components } from '../api/schema.gen';
import { unsavedChanges } from '../components/useUnsavedGuard';
import { startPath } from './returnPath';
import { sessionEvents } from './sessionEvents';

export type CurrentUser = components['schemas']['CurrentUserResponse'];
export type SignInOptions = components['schemas']['SignInOptionsResponse'];

/** The signed-in user, or null when nobody is. Never retried: a 401 is an answer, not a failure. */
export const sessionQuery = queryOptions({
  queryKey: ['session'],
  queryFn: async ({ client }): Promise<CurrentUser | null> => {
    try {
      const me = await unwrap(() => api.GET('/api/v1/auth/me'));
      if (!sessionEvents.setUser(me.userId, me.agencyId ?? null)) {
        // Another agency for the same user: an idle page restarts, and one that is editing keeps what it loaded with
        // (its user, permissions and agency) on screen beside the notice until the user chooses (activeAgency.ts,
        // D17). A different user: the page restarts, so keep nothing of theirs here.
        if (me.userId !== sessionEvents.currentUserId) return null;
        return client.getQueryData<CurrentUser | null>(['session']) ?? null;
      }
      return me;
    } catch (error) {
      // A locked session is not signed out (roadmap 1.5 PR 3a and 3b): the lock screen covers the page, which keeps its
      // user (sessionEvents.ts).
      if (error instanceof ApiProblem && error.code === ProblemCodes.sessionLocked) {
        return client.getQueryData<CurrentUser | null>(['session']) ?? null;
      }
      if (error instanceof ApiProblem && error.status === 401) {
        sessionEvents.setUser(undefined);
        return null;
      }
      throw error;
    }
  },
  retry: false,
  staleTime: 60_000,
});

export function useSession() {
  return useQuery(sessionQuery);
}

/** The signed-in user. Only for screens inside the signed-in layout, which guarantees one. */
export function useCurrentUser(): CurrentUser {
  const { data } = useQuery(sessionQuery);
  if (!data) throw new Error('useCurrentUser outside the signed-in layout');
  return data;
}

export function hasPermission(user: CurrentUser | null | undefined, permission: string): boolean {
  return user?.permissions.includes(permission) ?? false;
}

/** What the sign-in screen may offer, and the notice it shows before any field (roadmap 1.5 PR 4, CJIS AC-8). */
export const signInOptionsQuery = queryOptions({
  queryKey: ['sign-in-options'],
  queryFn: () => unwrap(() => api.GET('/api/v1/auth/options')),
  staleTime: Infinity,
});

export type SignInStep = { status: 'signed-in'; user: CurrentUser } | { status: 'second-factor-required' };

function stepOf(response: components['schemas']['SignInResponse']): SignInStep {
  if (response.status === 'signed-in' && response.user) return { status: 'signed-in', user: response.user };
  return { status: 'second-factor-required' };
}

/**
 * Every cached record belongs to the previous user (or to nobody): clear it all before a new session starts, so
 * nothing one user loaded can show to the next on a shared computer.
 */
function startSession(queryClient: QueryClient, user: CurrentUser) {
  forgetAntiforgeryToken();
  queryClient.clear();
  queryClient.setQueryData(sessionQuery.queryKey, user);
  sessionEvents.announceSignedIn(user.userId, user.agencyId ?? null);
}

/** Whether a sign-in was refused because the notice changed after the screen showed it (`notice-not-acknowledged`). */
export function noticeChanged(error: unknown): boolean {
  return error instanceof ApiProblem && error.code === ProblemCodes.noticeNotAcknowledged;
}

/**
 * The password step. `noticeVersion` is the notice the user was shown and acknowledged, by the button or by its tick: the
 * server refuses the sign-in, checking nothing, when its notice is another by now.
 */
export async function signIn(
  queryClient: QueryClient,
  email: string,
  password: string,
  noticeVersion: string,
): Promise<SignInStep> {
  forgetAntiforgeryToken();
  const step = stepOf(
    await unwrap(() =>
      api.POST('/api/v1/auth/sign-in', { body: { email, password, noticeAcknowledged: true, noticeVersion } }),
    ),
  );
  if (step.status === 'signed-in') startSession(queryClient, step.user);
  return step;
}

export async function submitSecondFactor(
  queryClient: QueryClient,
  code: string,
  useRecoveryCode: boolean,
): Promise<SignInStep> {
  const step = stepOf(await unwrap(() => api.POST('/api/v1/auth/sign-in/mfa', { body: { code, useRecoveryCode } })));
  if (step.status === 'signed-in') startSession(queryClient, step.user);
  return step;
}

/**
 * Ends the session at once: the lock screen's "Sign out", and the header's once the screens have let the page go
 * (`signOutAskingFirst`). The shell then shows sign-in (`showSignIn`).
 */
export async function signOut(queryClient: QueryClient) {
  try {
    await unwrap(() => api.POST('/api/v1/auth/sign-out'));
  } finally {
    forgetAntiforgeryToken();
    queryClient.clear();
    queryClient.setQueryData(sessionQuery.queryKey, null);
    sessionEvents.announceSignedOut();
  }
}

declare module '@tanstack/history' {
  interface HistoryState {
    /** Marks the navigation with which the header's "Sign out" asks the screens first (`signOutAskingFirst`). */
    signOutAsk?: number;
  }
}

let signOutAsks = 0;

/**
 * The header's "Sign out". It leaves the page, so a screen holding unsaved input asks first, in its own words, while the
 * session is still open (useUnsavedGuard): the router's blockers are asked with a navigation to sign-in, and a last
 * blocker ends the session once they all let the page go. It is last for that navigation because it is added in the same
 * tick as the navigation, which takes its list of blockers before anything is awaited (a screen's blocker is added again
 * on each render, so it may come after this one for a later navigation). "Cancel" there keeps the page and the session
 * as they were. That navigation goes no further: once the session has ended, `showSignIn` goes to sign-in.
 */
export function signOutAskingFirst(queryClient: QueryClient, router: AnyRouter) {
  const ask = ++signOutAsks;
  const lastBlocker: BlockerFn = ({ nextLocation }) => {
    // Used once: after a "Cancel" it lets the next navigation through and is gone.
    unblock();
    if (nextLocation.state.signOutAsk !== ask) return false;
    void signOut(queryClient);
    return true;
  };
  const unblock = router.history.block({ blockerFn: lastBlocker, enableBeforeUnload: false });
  void router.navigate({ to: '/sign-in', state: { signOutAsk: ask } });
}

/**
 * The session has ended (signed out here or in another tab, expired, or at its absolute limit; sessionEvents.ts): every
 * cached record is dropped and sign-in shown (main.tsx). A session that ended by itself comes back to this page; one that
 * somebody signed out of does not, here or in another tab of this app: whoever signs in next, perhaps somebody else, asked for no page
 * and starts on their starting screen (roadmap 3.11 PR 11). Nothing on the page can be
 * saved any more, so no screen's "Leave without saving?" is asked on the way: it would keep the page on show for whoever
 * is at the computer next, as the lock does not ask when it leaves for /account/unlock. The header's "Sign out" asks
 * before the session ends instead (`signOutAskingFirst`).
 */
export function showSignIn(queryClient: QueryClient, router: AnyRouter, reason: 'expired' | 'elsewhere') {
  queryClient.clear();
  queryClient.setQueryData(sessionQuery.queryKey, null);
  void router.navigate({
    to: '/sign-in',
    search: reason === 'expired' ? { returnTo: window.location.pathname + window.location.search } : {},
    ignoreBlocker: true,
  });
}

/**
 * Another user is now signed in than the one this page loaded for (another tab's news naming another user, or the
 * session query's /auth/me naming someone else; sessionEvents.ts): the app loads afresh at that user's start, which drops every
 * query, form value and component state the previous user's session left in memory (main.tsx). No screen's "Leave
 * site?" is asked on the way, as the lock does not ask when it leaves for /account/unlock: with nobody there to answer
 * it (the first user walked away), it would keep the first user's page on show for the second. The page is hidden
 * first, and its title (which may name a person or a record) is the app's, so nothing of it stays on screen while the
 * new load happens, or if it cannot.
 */
export function startAfreshForAnotherUser(queryClient: QueryClient) {
  unsavedChanges.leaveWithoutAsking();
  hidePage();
  queryClient.clear();
  window.location.assign(startPath);
}

/** Takes the page out of view and off the title, for a load as another user that is about to happen. */
export function hidePage() {
  document.documentElement.style.visibility = 'hidden';
  document.title = 'Authority Records';
}

/** True when a sign-in was refused because the account must first enrol a second factor (no session was made). */
export function mustEnrol(error: unknown): boolean {
  return error instanceof ApiProblem && error.code === ProblemCodes.mfaRequired;
}

/**
 * True when a sign-in was refused because the account must first set a new password (no session was made): a temporary
 * password from an administrator, a reset second factor, or a password that is too old or on the list of leaked ones
 * (roadmap 1.5, D14).
 */
export function mustSetPassword(error: unknown): boolean {
  return error instanceof ApiProblem && error.code === ProblemCodes.passwordChangeRequired;
}
