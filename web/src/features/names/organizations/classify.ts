// Classifying an existing organization (roadmap 1.13, D20): nothing is written until a person saves a type, one record or
// the selected ones, each its own save under its own lock and at the version the list showed. A record someone else is
// editing, or one changed since the list was read, is reported and skipped: never saved over.
import { ApiProblem, isProblem, ProblemCodes } from '../../../api/problems';
import { nameLockRoutes, saveOrganizationDetails, type Name } from '../api';
import { calendarDate } from '../nameDisplay';

export type ClassifyOutcome =
  | { kind: 'saved' }
  /** Someone else holds the record's lock: it is theirs to finish. */
  | { kind: 'locked'; holder?: string | undefined }
  /** The user holds the lock themselves, on another screen: classified there, so that edit is not cut short. */
  | { kind: 'yours' }
  /** Saved by someone since the list was read: shown again, never saved over. */
  | { kind: 'changed' }
  | { kind: 'failed'; message: string };

export interface ClassifyRoutes {
  /** The lock as it stands now (GET /{id}/lock), read without taking it: who holds it, if anyone. */
  state: () => Promise<{ isLocked: boolean; lockedBy?: { userId: string } | null }>;
  acquire: () => Promise<unknown>;
  release: () => Promise<unknown>;
  save: (body: Parameters<typeof saveOrganizationDetails>[1]) => Promise<unknown>;
}

const routesFor = (id: string): ClassifyRoutes => {
  const lock = nameLockRoutes(id);
  return {
    state: lock.state,
    acquire: lock.acquire,
    release: lock.release,
    save: (body) => saveOrganizationDetails(id, body),
  };
};

/**
 * Saves one organization's type: its lock, the save at the version the list showed (the closed date sent back as it was,
 * since the save replaces both), and the lock let go whatever happened. The server checks the type and the permission.
 */
export async function classifyOne(
  row: Pick<Name, 'id' | 'version' | 'closedOn' | 'isLocked' | 'lockedByUserId'>,
  code: string,
  userId: string,
  routes: ClassifyRoutes = routesFor(row.id),
): Promise<ClassifyOutcome> {
  if (row.isLocked && row.lockedByUserId === userId) return { kind: 'yours' };
  try {
    // Read again now, not from the list: taking a lock the user already holds succeeds, and letting it go afterwards
    // would cut short their edit on another screen.
    const now = await routes.state();
    if (now.isLocked && now.lockedBy?.userId === userId) return { kind: 'yours' };
    await routes.acquire();
  } catch (e) {
    if (e instanceof ApiProblem && e.isLockConflict)
      return { kind: 'locked', holder: e.problem.lockedBy?.displayName ?? undefined };
    return { kind: 'failed', message: messageOf(e) };
  }
  try {
    await routes.save({
      organizationType: code,
      closedOn: calendarDate(row.closedOn) ?? null,
      checkOrganizationFields: true,
      expectedVersion: row.version,
    });
    return { kind: 'saved' };
  } catch (e) {
    if (isProblem(e, ProblemCodes.concurrency)) return { kind: 'changed' };
    if (e instanceof ApiProblem && e.isLockConflict)
      return { kind: 'locked', holder: e.problem.lockedBy?.displayName ?? undefined };
    return { kind: 'failed', message: messageOf(e) };
  } finally {
    // A failed release only leaves the lock to lapse on the server.
    await routes.release().catch(() => undefined);
  }
}

function messageOf(e: unknown): string {
  if (e instanceof ApiProblem) {
    const fields = Object.values(e.problem.errors ?? {}).flat();
    return fields[0] ?? e.problem.detail ?? e.message;
  }
  return 'The server could not be reached.';
}

/** What a run's outcome says beside the record it was about. */
export function outcomeText(outcome: ClassifyOutcome): string {
  switch (outcome.kind) {
    case 'saved':
      return 'saved';
    case 'locked':
      return outcome.holder ? `skipped: ${outcome.holder} is editing it` : 'skipped: someone else is editing it';
    case 'yours':
      return 'skipped: you have it open for editing; classify it there';
    case 'changed':
      return 'skipped: it was changed after this list was read, so it is shown again';
    case 'failed':
      return `not saved: ${outcome.message}`;
  }
}
