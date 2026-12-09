// Session-wide reactions to the API, kept outside React so the HTTP client can report to them:
//  - an expired session (401 `unauthenticated`) clears every cached record and shows the sign-in screen;
//  - a session without a second factor (403 `mfa-required`) goes to the enrolment page, then back here;
//  - signing in or out in one tab is broadcast to the others, which clear their cache and re-check;
//  - the session moving to another agency than the page loaded for (409 `agency-changed`, or /auth/me naming another
//    agency) restarts the page, so nothing loaded in one agency is shown or saved in another (classic B0, D12, D17).
// Nothing about the session is kept in browser storage; the cookie is HttpOnly. See Documents/specs/frontend-shell.md.
import { ApiProblem, ProblemCodes } from '../api/problems';
import { currentReturnPath } from './returnPath';

type Message = { type: 'signed-in'; userId: string } | { type: 'signed-out' };

export interface SessionHandlers {
  /** The session ended or changed hands: drop every cached record and show sign-in. */
  onSignedOut: (reason: 'expired' | 'elsewhere') => void;
  /**
   * A different user is now signed in than the one this page loaded for (another tab, the classic view, or the
   * Razor sign-in): nothing of the previous user's may survive, cached or on screen, so start the app afresh.
   */
  onUserChanged: () => void;
  /**
   * The session now works in another agency than the one this page loaded for (another tab or the classic view
   * switched): everything on screen and cached belongs to the agency left, so start the app afresh in the new one.
   * B0b adds the notice for a tab that is editing; until then every tab restarts.
   */
  onAgencyChanged: () => void;
}

const channelName = 'authority-records-session';
const enrolmentPath = '/account/mfa';

class SessionEvents {
  private handlers: SessionHandlers | undefined;
  private channel: BroadcastChannel | undefined;
  private userId: string | undefined;
  // The agency this page loaded for (/auth/me's agencyId): undefined until known, null for a user in no agency (Super).
  private agencyId: string | null | undefined;

  connect(handlers: SessionHandlers) {
    this.handlers = handlers;
    if (typeof BroadcastChannel !== 'undefined' && !this.channel) {
      this.channel = new BroadcastChannel(channelName);
      this.channel.onmessage = (event: MessageEvent<Message>) => {
        if (event.data.type === 'signed-out') this.signedOut('elsewhere', false);
        else if (event.data.userId !== this.userId) this.handlers?.onUserChanged();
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
    if (this.userId !== undefined && userId !== undefined && userId !== this.userId) {
      this.handlers?.onUserChanged();
      return false;
    }
    // The same user, but the session has moved to another agency (classic B0, D17): the page restarts in that agency.
    // The header client.ts sends keeps naming the agency loaded for until then, so nothing here saves into the new one.
    if (userId !== undefined && this.agencyId !== undefined && agencyId !== undefined && agencyId !== this.agencyId) {
      this.handlers?.onAgencyChanged();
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

  announceSignedOut() {
    this.signedOut('elsewhere', true);
  }

  private signedOut(reason: 'expired' | 'elsewhere', broadcast: boolean) {
    this.userId = undefined;
    this.agencyId = undefined;
    if (broadcast) this.channel?.postMessage({ type: 'signed-out' } satisfies Message);
    this.handlers?.onSignedOut(reason);
  }

  /** Called by the HTTP client for every failed request. */
  reportProblem(problem: ApiProblem, url: string) {
    const path = safePathOf(url);
    if (path.startsWith('/api/v1/auth/sign-in')) return; // a wrong password or code is the form's business
    if (problem.status === 401 && problem.code === ProblemCodes.unauthenticated && this.userId !== undefined) {
      this.signedOut('expired', false);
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
