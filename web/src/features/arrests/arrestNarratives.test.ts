// The arrest as a narrative owner: who may write and delete, as the server's narrative guard checks, and the routes.
import { QueryClient } from '@tanstack/react-query';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { markArrestDeleted } from './api';
import { arrestNarrativeOwner } from './arrestNarratives';

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const noop = () => undefined;
const client = new QueryClient();

describe('the arrest as a narrative owner', () => {
  it('writes with arrest.write and records.write, deletes with arrest.write and records.delete', () => {
    const all = arrestNarrativeOwner('a1', user('arrest.write', 'records.write', 'records.delete'), client, {
      isEditing: true,
      mayChange: true,
      onActivity: noop,
    });
    expect(all).toMatchObject({ mayWrite: true, mayDelete: true, isEditing: true, noun: 'arrest' });
    expect(all.list.queryKey).toEqual(['arrests', 'detail', 'a1', 'narratives']);
    // They go with the filings of its report's case.
    expect(all.alsoInvalidates).toEqual([['cases', 'detail']]);
    // Without arrest.write the narrative permissions are not enough: the guard asks for both.
    expect(
      arrestNarrativeOwner('a1', user('records.write', 'records.delete'), client, {
        isEditing: true,
        mayChange: true,
        onActivity: noop,
      }),
    ).toMatchObject({ mayWrite: false, mayDelete: false });
    expect(
      arrestNarrativeOwner('a1', user('arrest.write', 'records.write'), client, {
        isEditing: false,
        mayChange: true,
        onActivity: noop,
      }),
    ).toMatchObject({ mayWrite: true, mayDelete: false, isEditing: false });
  });

  it('neither offers changes nor says "Press Modify" where the arrest offers no Modify and was not edited here', () => {
    const owner = arrestNarrativeOwner('a1', user('arrest.write', 'records.write', 'records.delete'), client, {
      isEditing: false,
      mayChange: false,
      onActivity: noop,
    });
    expect(owner).toMatchObject({ mayWrite: false, mayDelete: false });
  });

  it('reads nothing once the arrest is deleted in this tab', async () => {
    const c = new QueryClient();
    const owner = arrestNarrativeOwner('a2', user('arrest.read'), c, {
      isEditing: false,
      mayChange: false,
      onActivity: noop,
    });
    markArrestDeleted(c, 'a2');
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    await expect(c.fetchQuery(owner.list)).resolves.toEqual([]);
    expect(fetchSpy).not.toHaveBeenCalled();
    fetchSpy.mockRestore();
  });
});
