// The arrest as a narrative owner: who may write and delete, as the server's narrative guard checks, and the routes.
import type { CurrentUser } from '../../auth/session';
import { arrestNarrativeOwner } from './arrestNarratives';

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const noop = () => undefined;

describe('the arrest as a narrative owner', () => {
  it('writes with arrest.write and records.write, deletes with arrest.write and records.delete', () => {
    const all = arrestNarrativeOwner('a1', user('arrest.write', 'records.write', 'records.delete'), {
      isEditing: true,
      onActivity: noop,
    });
    expect(all).toMatchObject({ mayWrite: true, mayDelete: true, isEditing: true, noun: 'arrest' });
    expect(all.list.queryKey).toEqual(['arrests', 'detail', 'a1', 'narratives']);
    // Without arrest.write the narrative permissions are not enough: the guard asks for both.
    expect(
      arrestNarrativeOwner('a1', user('records.write', 'records.delete'), { isEditing: true, onActivity: noop }),
    ).toMatchObject({ mayWrite: false, mayDelete: false });
    expect(
      arrestNarrativeOwner('a1', user('arrest.write', 'records.write'), { isEditing: false, onActivity: noop }),
    ).toMatchObject({ mayWrite: true, mayDelete: false, isEditing: false });
  });
});
