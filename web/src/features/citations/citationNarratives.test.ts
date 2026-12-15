// The citation as a narrative owner: who may write and delete, as the server's narrative guard checks, the routes, and
// the gate that stops its list being read once the citation is deleted here.
import type { CurrentUser } from '../../auth/session';
import { citationNarrativeOwner } from './citationNarratives';

const user = (...permissions: string[]) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const noop = () => undefined;
const open = () => true;

describe('the citation as a narrative owner', () => {
  it('writes with citation.write and records.write, deletes with citation.write and records.delete', () => {
    const all = citationNarrativeOwner('c1', user('citation.write', 'records.write', 'records.delete'), {
      isEditing: true,
      onActivity: noop,
      enabled: open,
      offersModify: false,
    });
    expect(all).toMatchObject({ mayWrite: true, mayDelete: true, isEditing: true, noun: 'citation' });
    expect(all.list.queryKey).toEqual(['citations', 'detail', 'c1', 'narratives']);
    // Without citation.write the narrative permissions are not enough: the guard asks for both.
    expect(
      citationNarrativeOwner('c1', user('records.write', 'records.delete'), {
        isEditing: true,
        onActivity: noop,
        enabled: open,
        offersModify: false,
      }),
    ).toMatchObject({ mayWrite: false, mayDelete: false });
    expect(
      citationNarrativeOwner('c1', user('citation.write', 'records.write'), {
        isEditing: false,
        onActivity: noop,
        enabled: open,
        offersModify: true,
      }),
    ).toMatchObject({ mayWrite: true, mayDelete: false, isEditing: false, offersModify: true });
  });

  it('passes the citation’s own gate and Modify hint to the section as given', () => {
    let deleted = false;
    const owner = citationNarrativeOwner('c1', user('citation.read'), {
      isEditing: false,
      onActivity: noop,
      enabled: () => !deleted,
      offersModify: false,
    });
    expect(owner.enabled?.()).toBe(true);
    deleted = true;
    expect(owner.enabled?.()).toBe(false);
    expect(owner.offersModify).toBe(false);
  });
});
