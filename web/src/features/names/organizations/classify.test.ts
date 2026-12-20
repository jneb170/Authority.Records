// Classifying one organization (roadmap 1.13, D20): its own save under its own lock, a locked or changed record reported
// and skipped, and the lock always let go.
import { describe, expect, it, vi } from 'vitest';
import { ApiProblem } from '../../../api/problems';
import { classifyOne, outcomeText, type ClassifyRoutes } from './classify';

const row = { id: 'n1', version: 'v1', closedOn: '2025-08-31', isLocked: false, lockedByUserId: null };

const free = () => Promise.resolve({ isLocked: false, lockedBy: null });

const routes = (
  over: Partial<Record<Exclude<keyof ClassifyRoutes, 'state'>, () => Promise<unknown>>> & {
    state?: ClassifyRoutes['state'];
  } = {},
) => ({
  state: vi.fn(over.state ?? free),
  acquire: vi.fn(over.acquire ?? (() => Promise.resolve())),
  release: vi.fn(over.release ?? (() => Promise.resolve())),
  save: vi.fn(over.save ?? (() => Promise.resolve())),
});

describe('classifyOne', () => {
  it('saves the type at the version the list showed, keeping the closed date, under the lock', async () => {
    const r = routes();
    expect(await classifyOne(row, 'Business', 'me', r)).toEqual({ kind: 'saved' });
    expect(r.save).toHaveBeenCalledWith({
      organizationType: 'Business',
      closedOn: '2025-08-31',
      checkOrganizationFields: true,
      expectedVersion: 'v1',
    });
    expect(r.acquire.mock.invocationCallOrder[0]).toBeLessThan(r.save.mock.invocationCallOrder[0] ?? 0);
    expect(r.release).toHaveBeenCalled();
  });

  it('skips a record someone else is editing, naming them', async () => {
    const r = routes({
      acquire: () =>
        Promise.reject(
          new ApiProblem(409, { code: 'record.locked', lockedBy: { userId: 'u', displayName: 'Ofc. Ramirez' } }),
        ),
    });
    const outcome = await classifyOne(row, 'Business', 'me', r);
    expect(outcome).toEqual({ kind: 'locked', holder: 'Ofc. Ramirez' });
    expect(outcomeText(outcome)).toBe('skipped: Ofc. Ramirez is editing it');
    expect(r.save).not.toHaveBeenCalled();
    expect(r.release).not.toHaveBeenCalled();
  });

  it('never takes or lets go of a lock the user holds on another screen', async () => {
    const r = routes();
    expect(await classifyOne({ ...row, isLocked: true, lockedByUserId: 'me' }, 'Business', 'me', r)).toEqual({
      kind: 'yours',
    });
    expect(r.acquire).not.toHaveBeenCalled();
    expect(r.release).not.toHaveBeenCalled();
  });

  it('never takes or lets go of a lock the user took after the list was read', async () => {
    const r = routes({ state: () => Promise.resolve({ isLocked: true, lockedBy: { userId: 'me' } }) });
    expect(await classifyOne(row, 'Business', 'me', r)).toEqual({ kind: 'yours' });
    expect(r.acquire).not.toHaveBeenCalled();
    expect(r.release).not.toHaveBeenCalled();
  });

  it('skips a record changed since the list was read, and lets the lock go', async () => {
    const r = routes({ save: vi.fn(() => Promise.reject(new ApiProblem(409, { code: 'concurrency' }))) });
    expect(await classifyOne(row, 'Business', 'me', r)).toEqual({ kind: 'changed' });
    expect(r.release).toHaveBeenCalled();
  });

  it('reports any other refusal in the server’s words', async () => {
    const r = routes({
      save: vi.fn(() =>
        Promise.reject(
          new ApiProblem(400, { code: 'validation', errors: { OrganizationType: ['Unknown organization type.'] } }),
        ),
      ),
    });
    const outcome = await classifyOne(row, 'Nope', 'me', r);
    expect(outcome).toEqual({ kind: 'failed', message: 'Unknown organization type.' });
    expect(outcomeText(outcome)).toBe('not saved: Unknown organization type.');
  });
});
