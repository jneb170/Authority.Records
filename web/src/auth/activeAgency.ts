// The agency the session works in, as the React app chooses and follows it (classic B0, D14, D16 to D18, D21;
// Documents/specs/classic-B0-active-agency.md). The server is the authority throughout: it decides which agencies the
// account may work in, keeps the choice on the session, and refuses a request stating another agency than the
// session's (409 `agency-changed`). Here:
//  - a switch: `PUT /auth/active-agency`, then the query cache cleared whole, the other tabs told (`agency-changed` on
//    the session channel) and the user's start (`/app/start`) loaded afresh, so nothing of the agency left stays on screen or in memory (D16,
//    D18). Never while this tab is editing; the antiforgery token is kept (D13). Record locks are not touched (D14);
//  - a tab that learns the session moved (a broadcast, a 409, /auth/me): if it is idle it restarts the same way; if it
//    is editing (a record lock held by this tab, or a form with typed input) it keeps the work on screen and shows
//    the notice (AgencyChangedNotice.tsx), which switches back or discards (D17). While it shows something the server
//    says only once (`useShownOnce`), it restarts when the user has left that, and the agency selector waits too.
// Nothing agency-specific is kept in browser storage (D18).
import { useEffect, useSyncExternalStore } from 'react';
import type { QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../api/client';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { unsavedChanges } from '../components/useUnsavedGuard';
import { lockEvents } from '../locks/lockEvents';
import { startPath } from './returnPath';
import { sessionQuery, type CurrentUser } from './session';
import { sessionEvents } from './sessionEvents';

/** The agencies the session may switch to (/auth/me's `agencies`, the active one included); none for a Super user. */
export function agenciesOf(user: CurrentUser | null | undefined): CurrentUser['agencies'] {
  return user?.agencies ?? [];
}

/** Why this tab counts as editing: a record lock it edits under, or typed input not saved; undefined when idle. */
export type EditingReason = 'lock' | 'unsaved' | undefined;

/** Whether this tab is editing now (D16, D17). */
export function tabEditing(): EditingReason {
  if (lockEvents.editing()) return 'lock';
  if (unsavedChanges.any()) return 'unsaved';
  return undefined;
}

function subscribeEditing(listener: () => void): () => void {
  const stopLocks = lockEvents.subscribeEditing(listener);
  const stopForms = unsavedChanges.subscribe(listener);
  return () => {
    stopLocks();
    stopForms();
  };
}

/** Whether this tab is editing, kept current as locks are taken and forms are typed in. */
export function useTabEditing(): EditingReason {
  return useSyncExternalStore(subscribeEditing, tabEditing);
}

/** The full page load that starts the app afresh. An object, so a test can watch it. */
export const page = {
  load(href: string) {
    const target = new URL(href, window.location.href);
    const here = window.location;
    // The same document with a fragment (a link's own address, D21): assigning it would only scroll, so it reloads.
    if (target.hash && target.pathname === here.pathname && target.search === here.search) {
      window.history.replaceState(window.history.state, '', target.href);
      window.location.reload();
    } else window.location.assign(target.href);
  },
};

// Set once the page has begun loading afresh: a late answer (another 409, /auth/me) then changes nothing, so the load
// that a switch chose (the link's address, D21) is not replaced by the starting screen.
let restarting = false;

function restart(queryClient: QueryClient, href = startPath) {
  restarting = true;
  queryClient.clear();
  page.load(href);
}

// ----- Reads refused because the session moved ------------------------------------------------------------------------

/** A request refused because the session works in another agency than this page (409 `agency-changed`). */
export function isAgencyChanged(error: unknown): boolean {
  return error instanceof ApiProblem && error.status === 409 && error.code === ProblemCodes.agencyChanged;
}

/** A request refused because the session is locked (401 `session-locked`, roadmap 1.5): it waits for the unlock. */
export function isSessionLocked(error: unknown): boolean {
  return error instanceof ApiProblem && error.status === 401 && error.code === ProblemCodes.sessionLocked;
}

const waitsForUser = (error: unknown) => isAgencyChanged(error) || isSessionLocked(error);

// The longest a timer can wait: in effect, until the user chooses.
const untilChosen = 2_147_483_647;

/**
 * The query defaults' retry rule (main.tsx): a read refused for `agency-changed`, or for `session-locked`, neither fails
 * nor is sent again. It waits, keeping the data it had, so a screen that shows its error in place of the form (a
 * refetch on window focus, say) does not unmount the work the notice or the lock screen keeps (D17; roadmap 1.5 PR 3b).
 * The page then loads afresh, or after "Switch back" or the unlock the read is made anew (`readAgain`). Every other
 * failure follows `otherwise`.
 */
export function retryQuery(otherwise: (count: number, error: unknown) => boolean) {
  return (count: number, error: unknown) => waitsForUser(error) || otherwise(count, error);
}

/** The delay that goes with `retryQuery`: TanStack Query's own for every other failure. */
export function retryQueryDelay(count: number, error: unknown): number {
  return waitsForUser(error) ? untilChosen : Math.min(1000 * 2 ** count, 30_000);
}

/**
 * The session is unlocked (roadmap 1.5 PR 3b, layout/LockScreen.tsx): the reads that waited for it (or failed, where a
 * query takes no retry) go again.
 */
export function readAfterUnlock(queryClient: QueryClient) {
  readAgain(queryClient, isSessionLocked);
}

/** The session is back in this page's agency: the reads that waited (or failed, where a query takes no retry) go again. */
function readAgain(queryClient: QueryClient, refusedFor: (error: unknown) => boolean = isAgencyChanged) {
  const waiting = queryClient
    .getQueryCache()
    .findAll({ predicate: (q) => refusedFor(q.state.fetchFailureReason) || refusedFor(q.state.error) });
  if (waiting.length === 0) return;
  const filters = { predicate: (q: (typeof waiting)[number]) => waiting.includes(q) };
  // Cancelled first, back to the data they had; then read anew where a screen shows them.
  void queryClient.cancelQueries(filters).then(() => queryClient.invalidateQueries(filters));
}

/** Refused before it is sent: this tab is editing, and a switch would leave that work behind (D16). */
export class EditingInProgress extends Error {
  constructor(message = 'Save or discard what you are editing before you switch agency.') {
    super(message);
    this.name = 'EditingInProgress';
  }
}

/**
 * Moves the session to `agencyId` and starts the app afresh at `href` (their starting screen there unless a link named the agency, D21).
 * Throws the server's refusal (404 `not-found` for an agency the account may not work in, 503 `audit-unavailable`
 * when the switch could not be recorded), and then nothing has changed here either.
 */
export async function switchAgency(queryClient: QueryClient, agencyId: string, href = startPath): Promise<void> {
  if (tabEditing()) throw new EditingInProgress();
  // The selector is disabled meanwhile; this is for a confirmation already open when the thing arrived.
  if (shownOnce.size > 0) {
    throw new EditingInProgress('This page shows something only once. Finish with it before you switch agency.');
  }
  const user = await unwrap(() => api.PUT('/api/v1/auth/active-agency', { body: { agencyId } }));
  restarting = true;
  queryClient.clear();
  if (user.agencyId) sessionEvents.announceAgencyChanged(user.agencyId);
  page.load(href);
}

/**
 * "Switch back" on the notice: moves the session back to the agency this page loaded for, and the page carries on
 * with its work (D17). The other tabs are told, as for any switch. Throws the server's refusal.
 */
export async function switchBack(queryClient: QueryClient): Promise<void> {
  const agencyId = sessionEvents.currentAgencyId;
  if (!agencyId) return;
  const user = await unwrap(() => api.PUT('/api/v1/auth/active-agency', { body: { agencyId } }));
  if (user.agencyId !== agencyId) return; // moved again meanwhile: the notice stays, and says where
  queryClient.setQueryData<CurrentUser | null>(sessionQuery.queryKey, user);
  sessionEvents.announceAgencyChanged(agencyId);
  setNotice(undefined);
  readAgain(queryClient);
}

/** "Discard and continue" on the notice: what is typed here is dropped, and the app starts afresh where the session is. */
export function discardAndContinue(queryClient: QueryClient) {
  unsavedChanges.leaveWithoutAsking();
  setNotice(undefined);
  restart(queryClient);
}

/**
 * The session works in another agency than this page loaded for. An idle tab restarts in it; an editing tab keeps
 * its work and shows the notice; one that shows something once waits until it is left (`useShownOnce`). `agencyId` is the
 * session's agency when the news said it.
 */
export function followAgencyChange(queryClient: QueryClient, agencyId?: string) {
  if (restarting) return;
  if (tabEditing()) setNotice({ sessionAgencyId: agencyId, seq: ++noticeSeq });
  else if (shownOnce.size > 0) restartOnceLeft = queryClient;
  else restart(queryClient);
}

// What is on screen that the server says only once, and the restart that waits for it to be left.
const shownOnce = new Set<object>();
const shownOnceListeners = new Set<() => void>();
let restartOnceLeft: QueryClient | undefined;

function notifyShownOnce() {
  for (const listener of [...shownOnceListeners]) listener();
}

function subscribeShownOnce(listener: () => void): () => void {
  shownOnceListeners.add(listener);
  return () => {
    shownOnceListeners.delete(listener);
  };
}

/** Whether something shown only once is on screen: a switch chosen in this tab would take it away (AgencySwitcher.tsx). */
export function useHoldsShownOnce(): boolean {
  return useSyncExternalStore(subscribeShownOnce, holdsShownOnce);
}

/** Whether something shown only once is on screen now. */
export function holdsShownOnce(): boolean {
  return shownOnce.size > 0;
}

/**
 * For a page that shows what cannot be read again, a temporary password say, while it is mounted. It edits nothing, so a
 * session that moved to another agency needs no question; but a restart would take the only copy away unasked. The app
 * starts afresh as soon as the page is left, where the user was going. Setting up an agency moves the session by itself
 * when nobody chose an agency and the new one comes first (ActiveAgency.Resolve). `holding` is false while there is
 * nothing to hold; a page passes true from the moment it asks for such a thing, so none is lost on its way.
 */
export function useShownOnce(holding = true) {
  useEffect(() => {
    if (!holding) return;
    const shown = {};
    shownOnce.add(shown);
    notifyShownOnce();
    return () => {
      shownOnce.delete(shown);
      notifyShownOnce();
      if (!restartOnceLeft || shownOnce.size > 0) return;
      const queryClient = restartOnceLeft;
      restartOnceLeft = undefined;
      if (!restarting) restart(queryClient, window.location.href);
    };
  }, [holding]);
}

/** Another tab moved the session back to this page's agency: the notice, if shown, has nothing left to say. */
export function followAgencyRestored(queryClient: QueryClient) {
  restartOnceLeft = undefined;
  setNotice(undefined);
  readAgain(queryClient);
}

/**
 * The page came back from the browser's back-forward cache after it had begun to load afresh: it listens again, and
 * the browser asks again before a tab with unsaved input closes. main.tsx then reads the session again.
 */
export function pageRestored() {
  restarting = false;
  unsavedChanges.resumeAsking();
  sessionEvents.pageRestored();
}

// ----- The notice's state, outside React so the session events can open it ------------------------------------------

export interface AgencyNotice {
  /** The agency the session works in now, when the news said it; the notice asks /auth/me as well. */
  sessionAgencyId: string | undefined;
  /** Counts the news, so each piece has the notice ask again where the session is. */
  seq: number;
}

let notice: AgencyNotice | undefined;
let noticeSeq = 0;
const noticeListeners = new Set<() => void>();

function setNotice(next: AgencyNotice | undefined) {
  if (notice === undefined && next === undefined) return;
  notice = next;
  for (const listener of [...noticeListeners]) listener();
}

function subscribeNotice(listener: () => void): () => void {
  noticeListeners.add(listener);
  return () => {
    noticeListeners.delete(listener);
  };
}

/** The notice to show, if any (AgencyChangedNotice.tsx). */
export function useAgencyNotice(): AgencyNotice | undefined {
  return useSyncExternalStore(subscribeNotice, () => notice);
}

/** For tests: forgets the notice and any restart begun. */
export function resetActiveAgencyForTests() {
  restarting = false;
  shownOnce.clear();
  notifyShownOnce();
  restartOnceLeft = undefined;
  setNotice(undefined);
}
