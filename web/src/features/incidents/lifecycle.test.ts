import type { CurrentUser } from '../../auth/session';
import type { Incident } from './api';
import { incidentEditability } from './editability';
import { lifecycleActions } from './lifecycle';

const all = ['incident.write', 'incident.delete', 'incident.reopen', 'incident.archive', 'incident.void'];
const user = (permissions = all) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
const incident = (over: Partial<Incident> = {}) =>
  ({ id: 'i', status: 'Draft', isDeleted: false, isVoided: false, reviewStatus: 'NotRequired', ...over }) as Incident;
const ids = (i: Incident, editing: boolean, u = user()) => lifecycleActions(i, u, editing).map((a) => a.id);

describe('lifecycle actions offered, as the classic page offers them', () => {
  it('offers Open and Delete on a draft while editing, nothing in read mode', () => {
    expect(ids(incident(), true)).toEqual(['open', 'delete']);
    expect(ids(incident(), false)).toEqual([]);
  });

  it('offers Close on an open report while editing, and Void in read mode', () => {
    expect(ids(incident({ status: 'Open' }), true)).toEqual(['close']);
    expect(ids(incident({ status: 'Open' }), false)).toEqual(['void']);
  });

  it('offers Reopen, Archive and Void on a closed report, Void on an archived one', () => {
    expect(ids(incident({ status: 'Closed' }), false)).toEqual(['reopen', 'archive', 'void']);
    expect(ids(incident({ status: 'Archived' }), false)).toEqual(['void']);
  });

  it('offers only Restore on a deleted report, and nothing on a voided one', () => {
    expect(ids(incident({ isDeleted: true }), false)).toEqual(['restore']);
    expect(ids(incident({ status: 'Open', isVoided: true }), false)).toEqual([]);
  });

  it('offers no status action while another user holds the lock, as the classic page', () => {
    expect(lifecycleActions(incident({ status: 'Closed' }), user(), false, true)).toEqual([]);
    expect(lifecycleActions(incident({ status: 'Open' }), user(), false, true)).toEqual([]);
  });

  it('offers each action only to the permission the server checks for it', () => {
    expect(ids(incident(), true, user(['incident.write']))).toEqual(['open']);
    expect(ids(incident({ status: 'Closed' }), false, user(['incident.void']))).toEqual(['void']);
    expect(ids(incident({ isDeleted: true }), false, user(['incident.write']))).toEqual([]);
  });

  it('asks a reason for Void and Reopen, and needs the required fields for Open and Close', () => {
    const closed = lifecycleActions(incident({ status: 'Closed' }), user(), false);
    expect(closed.filter((a) => a.needsReason).map((a) => a.id)).toEqual(['reopen', 'void']);
    expect(lifecycleActions(incident(), user(), true).find((a) => a.id === 'open')?.needsReadiness).toBe(true);
  });
});

describe('lifecycle actions where the agency requires report approval (1.1)', () => {
  it('never offers Open on a draft that needs approval: a reviewer opens it', () => {
    expect(ids(incident({ reviewStatus: 'NotSubmitted' }), true)).toEqual(['delete']);
    expect(ids(incident({ reviewStatus: 'Returned' }), true)).toEqual(['delete']);
  });

  it('offers Close only once the report is approved', () => {
    expect(ids(incident({ status: 'Open', reviewStatus: 'Approved' }), true)).toEqual(['close']);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Reopened' }), true)).toEqual([]);
  });

  it('offers nothing that edits a report waiting for review, and still offers Void', () => {
    expect(ids(incident({ reviewStatus: 'Pending' }), true)).toEqual([]);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Pending' }), true)).toEqual(['void']);
  });
});

describe('incident editability', () => {
  it('makes a report waiting for review read only, and says why', () => {
    const e = incidentEditability(incident({ reviewStatus: 'Pending' }), user());
    expect(e.canModify).toBe(false);
    expect(e.reason).toMatch(/waiting for review/);
  });

  it('lets a writer modify a draft or open report', () => {
    expect(incidentEditability(incident(), user()).canModify).toBe(true);
    expect(incidentEditability(incident({ status: 'Open' }), user()).sections.offenses).toBe(true);
  });

  it('says why a closed, deleted or voided report, or a reader, cannot modify it', () => {
    expect(incidentEditability(incident({ status: 'Closed' }), user()).reason).toMatch(/Closed status/);
    expect(incidentEditability(incident({ isDeleted: true }), user()).reason).toMatch(/deleted/);
    expect(incidentEditability(incident({ status: 'Open', isVoided: true }), user()).canModify).toBe(false);
    expect(incidentEditability(incident(), user([])).reason).toMatch(/read this report but not edit/);
  });

  it('never lets supplements be written here', () => {
    expect(incidentEditability(incident(), user()).sections.supplements).toBe(false);
  });
});
