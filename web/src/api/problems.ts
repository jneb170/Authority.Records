// Problem details from the API (RFC 9457 with a stable `code`): Modules.Records.UI/Api/ApiProblems.cs.
// Screens branch on `code`, never on `status` or `title`.

export interface LockHolder {
  userId: string;
  displayName?: string | null;
}

/** One permission a change opens (422 `confirmation-required`), in the words the Roles page uses. */
export interface OpenedPermission {
  permission: string;
  area: string;
  description: string;
  /** For restricted access: what it opens and why it is kept apart, with the law the agency’s state has on file. */
  reason?: string | null;
}

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  code?: string;
  traceId?: string;
  /** Validation errors keyed by the validator's property names, such as `Details.Description`. */
  errors?: Record<string, string[]>;
  /** With a link refused because of its incident (422 `incident.link.voided`, `.archived`), the incident's id and number. */
  incidentId?: string;
  incidentRecordNumber?: number;
  /** With a citation not ready to issue (422 `citation.issue.incomplete`), what blocks it, in the server's words. */
  problems?: { code: string; message: string }[];
  /** With a change that opens restricted access unconfirmed (422 `confirmation-required`), the permissions it opens. */
  permissions?: string[];
  /** With a change that would leave the agency with no administrator (409 `last-administrator`), the first day without one (`yyyy-MM-dd`). */
  date?: string;
  /** With `permissions`: each one's area and description, and for restricted access the reason it is kept apart. */
  opens?: OpenedPermission[];
  /** With a lock conflict (409 `record.lock*`), who holds the lock. */
  lockedBy?: LockHolder | null;
  /**
   * With `lockedBy`: whether the agency's `LockTakeoverRoles` includes one of the caller's roles. Advice for showing
   * a take-over button, not a permission: the take-over still needs the record's write permission, and checks both.
   */
  canTakeOver?: boolean;
  /** With a refused save, renew or release (409 `record.lock*`): the caller's own lock was taken over. */
  takenOver?: LockTakenOver | null;
}

/**
 * Who took the caller's lock over, when (UTC, with its offset) and the reason they gave, as the caller may read it: a protected victim's
 * details can be replaced (`LockTakenOverResponse`).
 */
export interface LockTakenOver {
  userId: string;
  displayName?: string | null;
  takenAt: string;
  reason: string;
}

/** The codes the shell acts on. Others are shown as they come. */
export const ProblemCodes = {
  validation: 'validation',
  antiforgery: 'antiforgery',
  unauthenticated: 'unauthenticated',
  /**
   * 401: the session locked for inactivity (roadmap 1.5 PR 3a). Never "signed out": the lock screen covers the page,
   * which replays nothing until the unlock (auth/sessionEvents.ts, layout/LockScreen.tsx).
   */
  sessionLocked: 'session-locked',
  /**
   * 401: an administrator's change, and the password was given too long ago (roadmap 1.5 PR 7b). Never "signed out", and
   * nothing was done: client.ts asks for the password (auth/reauthentication.ts) and sends the request again.
   */
  reauthenticationRequired: 'reauthentication-required',
  /** This client's own, never the server's: the person closed that question, so the change was not made. */
  reauthenticationCancelled: 'reauthentication-cancelled',
  signInFailed: 'sign-in-failed',
  /**
   * 400: the sign-in did not acknowledge the notice shown before it, or acknowledged one that has changed since (roadmap 1.5
   * PR 4, CJIS AC-8). Nothing was checked: the screen reads the notice again and the user signs in again.
   */
  noticeNotAcknowledged: 'notice-not-acknowledged',
  forbidden: 'forbidden',
  mfaRequired: 'mfa-required',
  /**
   * 403: the account must set a new password first (roadmap 1.5, D14: a temporary password from an administrator, a reset
   * second factor, or a password that is too old or on the list of leaked ones). Sign-in issued no session; the password is set on the web app's /account/set-password.
   */
  passwordChangeRequired: 'password-change-required',
  notFound: 'not-found',
  concurrency: 'concurrency',
  demoLimit: 'demo-limit',
  rateLimited: 'rate-limited',
  serverError: 'server-error',
  /** A lock take-over that lost a race with another take-over or a save (409). */
  lockTakeoverConflict: 'record.lock.takeover.conflict',
  /** A lock take-over of a lock that had already been released or had lapsed (422). */
  lockTakeoverFree: 'record.lock.takeover.free',
  /** A lock take-over of the caller's own lock (422). */
  lockTakeoverOwn: 'record.lock.takeover.own',
  /** 403: the agency switched off the module the request needs (or a module it depends on). Its detail says which. */
  moduleSwitchedOff: 'module-switched-off',
  /**
   * 409: the session now works in another agency than the one this page loaded for (another tab switched), so nothing
   * ran. Never replayed: the page restarts in the session's agency (auth/sessionEvents.ts).
   */
  agencyChanged: 'agency-changed',
  /** 503: a search past its 10-second budget (roadmap 1.14, A6), never answered in part. Its detail says what to do. */
  searchTimeout: 'search-timeout',
  /** 503: a search that met a rebuild of the lists (roadmap 1.14, A6), never "nothing found". */
  searchRebuilding: 'search-rebuilding',
  /** 429: a third search while two of the user's are running (roadmap 1.14, A6): nothing was searched. */
  searchBusy: 'search-busy',
  /**
   * 422: a change to a role or to the agency's structure opens restricted access, or a module limited to units (roadmap 1.3R,
   * R10). Nothing was saved: `opens` says what it gives, and the change is sent again with `confirmRestrictedAccess`.
   */
  confirmationRequired: 'confirmation-required',
  /** 409: the change would leave the agency with no administrator on a day, today or later (1.3R, R14): `date` is the first. */
  lastAdministrator: 'last-administrator',
  /** 422: the agency has retired the role (1.3R, R5), so it is neither changed nor given. */
  roleRetired: 'role-retired',
} as const;

/** An API error. Thrown by `unwrap` and by the query and mutation hooks. */
export class ApiProblem extends Error {
  readonly status: number;
  readonly problem: ProblemDetails;

  constructor(status: number, problem: ProblemDetails) {
    super(problem.detail ?? problem.title ?? `Request failed (${status})`);
    this.name = 'ApiProblem';
    this.status = status;
    this.problem = problem;
  }

  get code(): string | undefined {
    return this.problem.code;
  }

  /** A refused lock step or a save without the lock: the domain's `record.lock*` codes. */
  get isLockConflict(): boolean {
    return this.status === 409 && (this.code?.startsWith('record.lock') ?? false);
  }
}

export function isProblem(error: unknown, code?: string): error is ApiProblem {
  return error instanceof ApiProblem && (code === undefined || error.code === code);
}

/** Reads a failed response's body as problem details, whatever it holds. */
export async function readProblem(response: Response): Promise<ApiProblem> {
  let body: ProblemDetails = {};
  try {
    const text = await response.text();
    if (text) body = JSON.parse(text) as ProblemDetails;
  } catch {
    // Not JSON (a proxy's error page): keep the status only.
  }
  return new ApiProblem(response.status, { status: response.status, ...body });
}
