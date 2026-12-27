// Session-wide reactions to the API, kept outside React so the HTTP client can report to them:
//  - an expired session (401 `unauthenticated`) clears every cached record and shows the sign-in screen;
//  - a session without a second factor (403 `mfa-required`) goes to the enrolment page, then back here;
//  - a session whose account must set a new password first (403 `password-change-required`, roadmap 1.5 D14) goes to
//    the set-password page, then back here;
//  - signing in or out in one tab is broadcast to the others, which clear their cache and re-check;
//  - the session moving to another agency than the page loaded for (409 `agency-changed`, /auth/me naming another
//    agency, or another tab's switch, broadcast as `agency-changed`) restarts an idle page, or shows an editing one
//    the notice, so nothing loaded in one agency is shown or saved in another (classic B0, D12, D16, D17);
//  - a locked session (401 `session-locked`) shows the lock screen over the page, and is never "signed out"; a lock, an
//    unlock or the user's activity in one tab is announced to the others, which ask the server (roadmap 1.5 PR 3a and
//    3b, auth/sessionLock.ts, layout/LockScreen.tsx). With no lock screen on show (a page outside the signed-in layout)
//    the page goes to /account/unlock and back here instead.
// Nothing about the session is kept in browser storage; the cookie is HttpOnly. See Documents/specs/frontend-shell.md.
import { ApiProblem, ProblemCodes } from '../api/problems';
import { unsavedChanges } from '../components/useUnsavedGuard';
import { currentReturnPath } from './returnPath';

type Message =
  | { type: 'signed-in'; userId: string }
  | { type: 'signed-out' }
  // Another tab moved this user's session to `agencyId` (classic B0, D16).
  | { type: 'agency-changed'; userId: string; agencyId: string }
  // Another tab saw this user's session lock, unlocked it, or reported their activity (roadmap 1.5 PR 3a and 3b): a
  // reason to ask the server (GET /api/v1/auth/session), never the answer.
  | { type: 'session-lock'; userId: string; event: SessionLockEvent };

/** What one tab tells the others about the idle lock. */
export type SessionLockEvent = 'activity' | 'locked' | 'unlocked';

export interface SessionHandlers {
  /**
   * The session ended by itself (`expired`), or somebody signed out here or in another tab, or it changed hands
   * (`elsewhere`): drop every cached record and show sign-in.
   */
  onSignedOut: (reason: 'expired' | 'elsewhere') => void;
  /**
   * A different user is now signed in than the one this page loaded for (another tab, the classic view, or the
   * Razor sign-in): nothing of the previous user's may survive, cached or on screen, so start the app afresh.
   */
  onUserChanged: () => void;
  /**
   * The session now works in another agency than the one this page loaded for (another tab or the classic view
   * switched): everything on screen and cached belongs to the agency left. An idle page starts afresh in the new
   * one; a page that is editing keeps its work and asks (auth/activeAgency.ts, D17). `agencyId` is the session's
   * agency when the news says it (a broadcast, /auth/me), undefined after a 409 `agency-changed`.
   */
  onAgencyChanged: (agencyId?: string) => void;
  /** Another tab moved the session back to the agency this page loaded for: its saves work again. */
  onAgencyRestored?: () => void;
}

const channelName = 'authority-records-session';
const enrolmentPath = '/account/mfa';
const setPasswordPath = '/account/set-password';
/** Where a locked session unlocks, and returns from (Modules.Records.UI/Pages/Account/Unlock.cshtml). */
export const unlockPath = '/account/unlock';

class SessionEvents {
  private handlers: SessionHandlers | undefined;
  private channel: BroadcastChannel | undefined;
  private userId: string | undefined;
  // The agency this page loaded for (/auth/me's agencyId): undefined until known, null for a user in no agency (Super).
  private agencyId: string | null | undefined;
  private lockListeners = new Set<(event: SessionLockEvent) => void>();
  // The lock screen's way to cover the page (auth/sessionLock.ts), while the signed-in layout is on show.
  private coverPage: (() => void) | undefined;
  private leaving = false;
  private sentToNewPassword = false;
  // This page signed in as another user and is loading afresh: what the last user's requests are answered changes nothing.
  private startingOver = false;

  connect(handlers: SessionHandlers) {
    this.handlers = handlers;
    this.leaving = false;
    this.sentToNewPassword = false;
    this.startingOver = false;
    if (typeof BroadcastChannel !== 'undefined' && !this.channel) {
      this.channel = new BroadcastChannel(channelName);
      this.channel.onmessage = (event: MessageEvent<Message>) => {
        const message = event.data;
        if (message.type === 'signed-out') this.signedOut('elsewhere', false);
        else if (message.userId !== this.userId) this.handlers?.onUserChanged();
        else if (message.type === 'agency-changed') this.agencyAnnounced(message.agencyId);
        else if (message.type === 'session-lock') this.lockListeners.forEach((listener) => listener(message.event));
      };
    }
  }

  /**
   * Who the app believes is signed in; set from every /auth/me answer. An answer naming a different user than the one
   * before means the session changed hands outside this page: the page starts afresh rather than show the new user
   * anything the previous one loaded (and the replay guard in client.ts keeps comparing with the original user).
   * Returns false when that happened, so the caller does not adopt the new user's data into this page.
   */
  setUser(userId: string | undefined, agencyId?: string | null): boolean {
    if (this.startingOver) return userId === this.userId;
    if (this.userId !== undefined && userId !== undefined && userId !== this.userId) {
      this.handlers?.onUserChanged();
      return false;
    }
    // The same user, but the session has moved to another agency (classic B0, D17): an idle page restarts in it, and
    // one that is editing shows the notice (auth/activeAgency.ts). The header client.ts sends keeps naming the agency
    // loaded for meanwhile, so nothing here saves into the new one.
    if (userId !== undefined && this.agencyId !== undefined && agencyId !== undefined && agencyId !== this.agencyId) {
      this.handlers?.onAgencyChanged(agencyId ?? undefined);
      return false;
    }
    this.userId = userId;
    if (userId === undefined) this.agencyId = undefined;
    else if (agencyId !== undefined) this.agencyId = agencyId;
    return true;
  }

  get currentUserId() {
    return this.userId;
  }

  /** The agency this page loaded for, which every request states (client.ts); undefined until known, null for none. */
  get currentAgencyId() {
    return this.agencyId;
  }

  announceSignedIn(userId: string, agencyId: string | null) {
    this.userId = userId;
    this.agencyId = agencyId;
    this.channel?.postMessage({ type: 'signed-in', userId } satisfies Message);
  }

  /**
   * This tab signed in as another user without signing out (a demo visitor's change of role, auth/demoRole.ts), and is about to load
   * afresh as them: the other tabs do the same. This page keeps the user it loaded for until then, so if the browser brings it
   * back it starts afresh too.
   */
  announceChangedUser(userId: string) {
    this.startingOver = true;
    this.channel?.postMessage({ type: 'signed-in', userId } satisfies Message);
  }

  announceSignedOut() {
    this.signedOut('elsewhere', true);
  }

  /**
   * This tab moved the session to `agencyId` (a switch, or "Switch back"): the other tabs restart, or ask, or learn
   * that their agency is back. The page's own agency is not changed here: a switching page is about to load afresh,
   * and one that switched back is in its own agency again.
   */
  announceAgencyChanged(agencyId: string) {
    if (this.userId === undefined) return;
    this.channel?.postMessage({ type: 'agency-changed', userId: this.userId, agencyId } satisfies Message);
  }

  /** Listens for the other tabs' news of the idle lock (auth/sessionLock.ts). Returns the way to stop. */
  onSessionLockNews(listener: (event: SessionLockEvent) => void): () => void {
    this.lockListeners.add(listener);
    return () => this.lockListeners.delete(listener);
  }

  /** Tells the other tabs of this user that the session locked, or that the user was active here. */
  announceSessionLock(event: SessionLockEvent) {
    if (this.userId === undefined) return;
    this.channel?.postMessage({ type: 'session-lock', userId: this.userId, event } satisfies Message);
  }

  /**
   * Where a locked session's page is covered (auth/sessionLock.ts, while the signed-in layout is on show). Returns the
   * way to stop.
   */
  onSessionLocked(cover: () => void): () => void {
    this.coverPage = cover;
    return () => {
      if (this.coverPage === cover) this.coverPage = undefined;
    };
  }

  /**
   * The session is locked (roadmap 1.5, D5): the lock screen covers the page, which keeps its state and unsaved work
   * until the user unlocks (roadmap 1.5 PR 3b). Nothing is cleared and nothing is replayed; the user is the same one.
   * With no lock screen on show (a page outside the signed-in layout), the page leaves for /account/unlock, which
   * returns here once the session is unlocked.
   */
  sessionLocked() {
    if (this.coverPage) {
      this.coverPage();
      return;
    }
    if (this.leaving) return;
    this.leaving = true;
    this.announceSessionLock('locked');
    // No "Leave site?" for a form with unsaved input: with nobody there to answer it, the prompt would keep the page on
    // show. The page is hidden first, so nothing of it stays on screen while the unlock page loads, or if it cannot.
    unsavedChanges.leaveWithoutAsking();
    document.documentElement.style.visibility = 'hidden';
    window.location.assign(`${unlockPath}?returnUrl=${encodeURIComponent(currentReturnPath())}`);
  }

  /** The page came back from the browser's back-forward cache: a password still to be set leads to its page again. */
  pageRestored() {
    this.sentToNewPassword = false;
    this.startingOver = false;
  }

  /**
   * The session reached its absolute limit (roadmap 1.5, D3) while the server could not say so: the page clears its
   * cache and shows sign-in, locked or not, as an ended session's 401 `unauthenticated` would.
   */
  sessionEnded() {
    if (this.userId === undefined) return;
    this.signedOut('expired', false);
  }

  private agencyAnnounced(agencyId: string) {
    // Not yet known (the first /auth/me still on its way): that answer will say where the session is.
    if (this.agencyId === undefined) return;
    if (agencyId === this.agencyId) this.handlers?.onAgencyRestored?.();
    else this.handlers?.onAgencyChanged(agencyId);
  }

  private signedOut(reason: 'expired' | 'elsewhere', broadcast: boolean) {
    if (this.startingOver) return;
    this.userId = undefined;
    this.agencyId = undefined;
    if (broadcast) this.channel?.postMessage({ type: 'signed-out' } satisfies Message);
    this.handlers?.onSignedOut(reason);
  }

  /** Called by the HTTP client for every failed request. */
  reportProblem(problem: ApiProblem, url: string) {
    const path = safePathOf(url);
    if (path.startsWith('/api/v1/auth/sign-in')) return; // a wrong password or code is the form's business
    if (problem.status === 401 && problem.code === ProblemCodes.sessionLocked) {
      // Locked, not signed out: never clear the cache or show sign-in for it.
      this.sessionLocked();
    } else if (problem.status === 401 && problem.code === ProblemCodes.unauthenticated && this.userId !== undefined) {
      this.signedOut('expired', false);
    } else if (problem.status === 403 && problem.code === ProblemCodes.passwordChangeRequired) {
      // Once for each page: another sign-in of the user can find the password too old while something is being typed here, and
      // whoever answers "Leave site?" with staying, to copy it, is not asked again at every request. Each still says why it failed.
      if (this.sentToNewPassword) return;
      this.sentToNewPassword = true;
      window.location.assign(`${setPasswordPath}?returnUrl=${encodeURIComponent(currentReturnPath())}`);
    } else if (problem.status === 403 && problem.code === ProblemCodes.mfaRequired) {
      window.location.assign(`${enrolmentPath}?returnUrl=${encodeURIComponent(currentReturnPath())}`);
    } else if (problem.status === 409 && problem.code === ProblemCodes.agencyChanged) {
      // Nothing ran on the server; the request is never sent again (client.ts replays only after `antiforgery`).
      this.handlers?.onAgencyChanged();
    }
  }

  /** Before replaying a request: is the same user still signed in? If not, everything is cleared. */
  async sameUserStillSignedIn(): Promise<boolean> {
    // Nobody signed in here (the sign-in steps themselves): there is no user to protect, so the retry may go ahead.
    if (this.userId === undefined) return true;
    const response = await fetch('/api/v1/auth/me', {
      credentials: 'same-origin',
      headers: { Accept: 'application/json' },
    });
    if (response.status === 401) {
      // Locked meanwhile: the request is not sent again, and the user is not signed out (roadmap 1.5 PR 3a).
      const problem = (await response
        .clone()
        .json()
        .catch(() => undefined)) as { code?: string } | undefined;
      if (problem?.code === ProblemCodes.sessionLocked) {
        this.sessionLocked();
        return false;
      }
    }
    const me = response.ok ? ((await response.json()) as { userId: string }) : undefined;
    if (me && me.userId === this.userId) return true;
    this.signedOut(me ? 'elsewhere' : 'expired', false);
    return false;
  }
}

function safePathOf(url: string): string {
  try {
    return new URL(url, window.location.origin).pathname;
  } catch {
    return '';
  }
}

export const sessionEvents = new SessionEvents();
