import type { CurrentUser } from '../../auth/session';
import type { Incident } from './api';
import { incidentEditability } from './editability';
import { lifecycleActions, readinessStep } from './lifecycle';
import { reviewGates, type ReviewGates } from './review/approval';
import type { IncidentReview } from './api';

const all = ['incident.write', 'incident.delete', 'incident.reopen', 'incident.archive', 'incident.void'];
const user = (permissions = all) => ({ userId: 'u', permissions, roles: [] }) as unknown as CurrentUser;
// A new draft is NotSubmitted whatever the agency's setting (Incident.Review.cs); a report opened without review is
// NotRequired.
const incident = (over: Partial<Incident> = {}) =>
  ({ id: 'i', status: 'Draft', isDeleted: false, isVoided: false, reviewStatus: 'NotSubmitted', ...over }) as Incident;
// The review read's gates (#285): `off` where the agency does not review the report's type.
const off: ReviewGates = { openNeedsApproval: false, closeNeedsApproval: false };
// `unknown`: the review read has not answered yet (no gates).
const unknown = 'unknown' as const;
const ids = (i: Incident, editing: boolean, u = user(), gates: ReviewGates | typeof unknown = off) =>
  lifecycleActions(i, u, editing, false, gates === unknown ? undefined : gates).map((a) => a.id);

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
    expect(lifecycleActions(incident(), user(), true, false, off).find((a) => a.id === 'open')?.needsReadiness).toBe(
      true,
    );
  });

  it('opens a returned draft and closes a reopened report, as the server does once review is off', () => {
    expect(ids(incident({ reviewStatus: 'Returned' }), true)).toEqual(['open', 'delete']);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Reopened' }), true)).toEqual(['close']);
  });
});

describe('lifecycle actions where the review read says approval comes first (1.1, #285)', () => {
  it('never offers Open on a draft that only an approval opens: the review slot offers Submit', () => {
    const gates = { openNeedsApproval: true, closeNeedsApproval: false };
    expect(ids(incident({ reviewStatus: 'NotSubmitted' }), true, user(), gates)).toEqual(['delete']);
    expect(ids(incident({ reviewStatus: 'Returned' }), true, user(), gates)).toEqual(['delete']);
  });

  it('offers Close only where the review read says closing needs no approval', () => {
    const open = incident({ status: 'Open', reviewStatus: 'Reopened' });
    expect(ids(open, true, user(), { openNeedsApproval: false, closeNeedsApproval: true })).toEqual([]);
    expect(ids(open, true, user(), off)).toEqual(['close']);
  });
});

describe('lifecycle actions before the review read answers', () => {
  it('offers no Open on a draft, as the recommended default requires approval', () => {
    expect(ids(incident(), true, user(), unknown)).toEqual(['delete']);
  });

  it('offers Close only on a report opened without review or approved', () => {
    expect(ids(incident({ status: 'Open', reviewStatus: 'NotRequired' }), true, user(), unknown)).toEqual(['close']);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Approved' }), true, user(), unknown)).toEqual(['close']);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Reopened' }), true, user(), unknown)).toEqual([]);
    expect(ids(incident({ status: 'Open', reviewStatus: 'Amended' }), true, user(), unknown)).toEqual([]);
  });
});

describe('a report waiting for review', () => {
  it('offers nothing that edits it, and still offers Void, whatever the gates', () => {
    for (const gates of [off, { openNeedsApproval: true, closeNeedsApproval: true }, unknown]) {
      expect(ids(incident({ reviewStatus: 'Pending' }), true, user(), gates)).toEqual([]);
      expect(ids(incident({ status: 'Open', reviewStatus: 'Pending' }), true, user(), gates)).toEqual(['void']);
    }
  });
});

describe('the readiness list heading', () => {
  const needs = { openNeedsApproval: true, closeNeedsApproval: true };

  it('names the step the server allows next', () => {
    expect(readinessStep(incident(), off)).toBe('open this report');
    expect(readinessStep(incident({ status: 'Open' }), off)).toBe('close this report');
    expect(readinessStep(incident(), needs)).toBe('submit this report for review');
    expect(readinessStep(incident({ status: 'Open', reviewStatus: 'Reopened' }), needs)).toBe(
      'submit this report for review',
    );
  });

  it('says to save and release first while editing, as the review slot does', () => {
    expect(readinessStep(incident(), needs, true)).toBe('save and release this report, then submit it for review');
    expect(readinessStep(incident(), off, true)).toBe('open this report');
  });

  it('names both steps before the review answers, except on an approved or unreviewed open report', () => {
    expect(readinessStep(incident())).toBe('open this report or submit it for review');
    expect(readinessStep(incident({ status: 'Open', reviewStatus: 'Reopened' }))).toBe(
      'close this report or submit it for review',
    );
    expect(readinessStep(incident({ status: 'Open', reviewStatus: 'Approved' }))).toBe('close this report');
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
    // Sent back for approval by an amendment, it is edited without a reason, its narratives still as approved.
    const amended = incidentEditability(incident({ status: 'Open', reviewStatus: 'Amended' }), user());
    expect(amended.modifyNeedsReason).toBe(false);
    expect(amended.sections.details).toBe(true);
    expect(amended.sections.narratives).toBe(false);
    expect(
      incidentEditability(incident({ status: 'Open', reviewStatus: 'Approved' }), user([])).modifyNeedsReason,
    ).toBe(false);
  });

  it('never lets supplements be written here', () => {
    expect(incidentEditability(incident(), user()).sections.supplements).toBe(false);
  });
});

describe('the review gates', () => {
  const review = (reviewStatus: string, closeNeedsApproval: boolean) =>
    ({ reviewStatus, actions: { openNeedsApproval: false, closeNeedsApproval } }) as unknown as IncidentReview;

  it("are the review read's while it describes the report on screen", () => {
    expect(reviewGates(review('Approved', false), { reviewStatus: 'Approved' })).toEqual({
      openNeedsApproval: false,
      closeNeedsApproval: false,
      reopenRequestWaiting: false,
    });
  });

  it('hold back Archive while a request to reopen the closed report waits (1.1 PR 8)', () => {
    const waiting = { ...review('Approved', false), pendingReopenRequestId: 'q1' } as unknown as IncidentReview;
    const closed = incident({ status: 'Closed', reviewStatus: 'Approved' });
    const gates = reviewGates(waiting, closed);
    expect(gates?.reopenRequestWaiting).toBe(true);
    expect(ids(closed, false, user(), gates ?? unknown)).toEqual(['reopen', 'void']);
  });

  it('give way to the default while the review describes an earlier state of the report', () => {
    // Reopened a moment ago: the review still says Approved (and Close allowed), the record says Reopened.
    const reopened = incident({ status: 'Open', reviewStatus: 'Reopened' });
    expect(reviewGates(review('Approved', false), reopened)).toBeUndefined();
    expect(ids(reopened, true, user(), reviewGates(review('Approved', false), reopened) ?? unknown)).not.toContain(
      'close',
    );
  });
});
