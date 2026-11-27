import { describe, expect, it } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { arrestActions } from './lifecycle';

const user = (...permissions: string[]) => ({ userId: 'me', permissions }) as unknown as CurrentUser;
const writer = user('arrest.read', 'arrest.write', 'arrest.delete');
const ids = (status: string, isFinalized = false, u = writer, editing = false, held = false) =>
  arrestActions({ status, isFinalized }, u, editing, held).map((a) => a.id);

describe('the arrest lifecycle actions', () => {
  it('offers what the server would accept, by status', () => {
    expect(ids('Draft')).toEqual(['open', 'delete']);
    expect(ids('Open')).toEqual(['finalize', 'close']);
    expect(ids('Open', true)).toEqual(['close']);
    // Archive needs a final arrest (arrest.archive.not-final): a closed one that is not is offered Finalize first.
    expect(ids('Closed')).toEqual(['finalize']);
    expect(ids('Closed', true)).toEqual(['archive']);
    expect(ids('Archived', true)).toEqual([]);
    expect(ids('Something new')).toEqual([]);
  });

  it('follows the permissions: delete needs arrest.delete, the rest arrest.write', () => {
    expect(ids('Draft', false, user('arrest.read', 'arrest.write'))).toEqual(['open']);
    expect(ids('Draft', false, user('arrest.read', 'arrest.delete'))).toEqual(['delete']);
    expect(ids('Open', false, user('arrest.read'))).toEqual([]);
  });

  it('offers nothing while this user edits (save or release first) or someone else holds the lock', () => {
    expect(ids('Draft', false, writer, true)).toEqual([]);
    expect(ids('Open', false, writer, false, true)).toEqual([]);
  });
});
