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

describe('the arrest lifecycle actions where the agency reviews arrest reports (1.1 PR 7)', () => {
  const gated = (status: string, review: Parameters<typeof arrestActions>[4], isFinalized = false) =>
    arrestActions({ status, isFinalized }, writer, false, false, review).map((a) => a.id);
  const none = { openNeedsApproval: false, closeNeedsApproval: false, pending: false };

  it('offers Open only where no approval is needed, and nothing but Withdraw (in the review) while one waits', () => {
    expect(gated('Draft', { ...none, openNeedsApproval: true })).toEqual(['delete']);
    expect(gated('Draft', { ...none, openNeedsApproval: true, closeNeedsApproval: true, pending: true })).toEqual([]);
    expect(gated('Draft', none)).toEqual(['open', 'delete']);
  });

  it('holds Finalize and Close until the open arrest is approved', () => {
    expect(gated('Open', { ...none, closeNeedsApproval: true })).toEqual([]);
    expect(gated('Open', none)).toEqual(['finalize', 'close']);
    // A closed arrest not yet final is still offered Finalize: the server gates only an open one.
    expect(gated('Closed', { ...none, closeNeedsApproval: true })).toEqual(['finalize']);
  });

  it('offers the actions as before until the review has been read', () => {
    expect(gated('Draft', undefined)).toEqual(['open', 'delete']);
  });
});

describe('the arrest lifecycle actions where the agency requires an arrest type (usability item 7)', () => {
  const typed = (status: string, typeMissing: boolean, isFinalized = false) =>
    arrestActions({ status, isFinalized }, writer, false, false, undefined, typeMissing).map((a) => a.id);

  it('holds Finalize and Close on an open arrest without one, as the server does, and never Open or Delete', () => {
    expect(typed('Open', true)).toEqual([]);
    expect(typed('Open', false)).toEqual(['finalize', 'close']);
    expect(typed('Draft', true)).toEqual(['open', 'delete']);
    // A closed arrest cannot be locked to add one, so it is still finalized.
    expect(typed('Closed', true)).toEqual(['finalize']);
  });
});
