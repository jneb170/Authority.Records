// Problem details from the API (RFC 9457 with a stable `code`): Modules.Records.UI/Api/ApiProblems.cs.
// Screens branch on `code`, never on `status` or `title`.

export interface LockHolder {
  userId: string;
  displayName?: string | null;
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
  /** With a lock conflict (409 `record.lock*`), who holds the lock. */
  lockedBy?: LockHolder | null;
}

/** The codes the shell acts on. Others are shown as they come. */
export const ProblemCodes = {
  validation: 'validation',
  antiforgery: 'antiforgery',
  unauthenticated: 'unauthenticated',
  signInFailed: 'sign-in-failed',
  forbidden: 'forbidden',
  mfaRequired: 'mfa-required',
  notFound: 'not-found',
  concurrency: 'concurrency',
  demoLimit: 'demo-limit',
  rateLimited: 'rate-limited',
  serverError: 'server-error',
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
