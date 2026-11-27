import type { CurrentUser } from '../../auth/session';
import type { Incident } from './api';
import { incidentEditability } from './editability';
import { lifecycleActions, readinessStep } from './lifecycle';
import type { ApprovalPolicy } from './review/approval';

const all = ['incident.write', 'incident.delete', 'incident.reopen', 'incident.archive', 'incident.void'];
const user = (permissions = all) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
// A new draft is NotSubmitted whatever the agency's setting (Incident.Review.cs); a report opened without review is
// NotRequired.
const incident = (over: Partial<Incident> = {}) =>
  ({ id: 'i', status: 'Draft', isDeleted: false, isVoided: false, reviewStatus: 'NotSubmitted', ...over }) as Incident;
const ids = (i: Incident, editing: boolean, u = user(), approval: ApprovalPolicy = 'off') =>
  lifecycleActions(i, u, editing, false, approval).map((a) => a.id);

describe('lifecycle actions offered where review is off, as the classic page offers them', () => {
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
    expect(lifecycleActions(incident(), user(), true, false, 'off').find((a) => a.id === 'open')?.needsReadiness).toBe(
      true,
    );
  });

  it('opens a returned draft and closes a reopened report, as the server does once review is off', () => {
    expect(ids(incident({ reviewStatus: 'Returned' }), true)).toEqual(['open', 'delete']);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Reopened' }), true)).toEqual(['close']);
  });
});

// 'unknown' is what the screen has until /agency/settings carries the setting: it follows the recommended default.
describe.each<ApprovalPolicy>(['required', 'unknown'])('lifecycle actions where approval is %s (1.1)', (approval) => {
  it('never offers Open on a draft: a reviewer opens it', () => {
    expect(ids(incident({ reviewStatus: 'NotSubmitted' }), true, user(), approval)).toEqual(['delete']);
    expect(ids(incident({ reviewStatus: 'Returned' }), true, user(), approval)).toEqual(['delete']);
  });

  it('offers Close on a report opened without review or approved, not on one awaiting approval again', () => {
    expect(ids(incident({ status: 'Open', reviewStatus: 'NotRequired' }), true, user(), approval)).toEqual(['close']);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Approved' }), true, user(), approval)).toEqual(['close']);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Reopened' }), true, user(), approval)).toEqual([]);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Amended' }), true, user(), approval)).toEqual([]);
  });
});

describe.each<ApprovalPolicy>(['required', 'unknown', 'off'])(
  'a report waiting for review, approval %s',
  (approval) => {
    it('offers nothing that edits it, and still offers Void', () => {
      expect(ids(incident({ reviewStatus: 'Pending' }), true, user(), approval)).toEqual([]);
      expect(ids(incident({ status: 'Open', reviewStatus: 'Pending' }), true, user(), approval)).toEqual(['void']);
    });
  },
);

describe('the readiness list heading', () => {
  it('names the next step the agency allows', () => {
    expect(readinessStep(incident(), 'off')).toBe('open this report');
    expect(readinessStep(incident(), 'required')).toBe('submit this report for review');
    expect(readinessStep(incident(), 'unknown')).toBe('open this report or submit it for review');
  });

  it('says close on an approved or unreviewed open report, whatever the setting', () => {
    for (const approval of ['off', 'required', 'unknown'] as const) {
      expect(readinessStep(incident({ status: 'Open', reviewStatus: 'Approved' }), approval)).toBe('close this report');
      expect(readinessStep(incident({ status: 'Open', reviewStatus: 'NotRequired' }), approval)).toBe(
        'close this report',
      );
    }
    expect(readinessStep(incident({ status: 'Open', reviewStatus: 'Reopened' }), 'required')).toBe(
      'submit this report for review',
    );
    expect(readinessStep(incident({ status: 'Open', reviewStatus: 'Reopened' }), 'unknown')).toBe(
      'close this report or submit it for review',
    );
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

  it('lets an approved open report be modified with a reason, its own narratives fixed (1.1 PR 3)', () => {
    const e = incidentEditability(incident({ status: 'Open', reviewStatus: 'Approved' }), user());
    expect(e.canModify).toBe(true);
    expect(e.modifyNeedsReason).toBe(true);
    expect(e.sections.details).toBe(true);
    expect(e.sections.narratives).toBe(false);
    expect(incidentEditability(incident({ status: 'Open' }), user()).modifyNeedsReason).toBe(false);
    expect(
      incidentEditability(incident({ status: 'Open', reviewStatus: 'Approved' }), user([])).modifyNeedsReason,
    ).toBe(false);
  });

  it('never lets supplements be written here', () => {
    expect(incidentEditability(incident(), user()).sections.supplements).toBe(false);
  });
});
