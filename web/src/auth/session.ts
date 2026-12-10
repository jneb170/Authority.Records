// Who is signed in, and signing in and out, over /api/v1/auth (Modules.Records.UI/Api/AuthApiEndpoints.cs).
import { queryOptions, useQuery, type QueryClient } from '@tanstack/react-query';
import { api, forgetAntiforgeryToken, unwrap } from '../api/client';
import { ApiProblem, ProblemCodes } from '../api/problems';
import type { components } from '../api/schema.gen';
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
      // A locked session is not signed out (roadmap 1.5 PR 3a): the page is on its way to the unlock page
      // (sessionEvents.ts), and keeps its user until then.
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

export async function signIn(queryClient: QueryClient, email: string, password: string): Promise<SignInStep> {
  forgetAntiforgeryToken();
  const step = stepOf(await unwrap(() => api.POST('/api/v1/auth/sign-in', { body: { email, password } })));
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

/** True when a sign-in was refused because the account must first enrol a second factor (no session was made). */
export function mustEnrol(error: unknown): boolean {
  return error instanceof ApiProblem && error.code === ProblemCodes.mfaRequired;
}
