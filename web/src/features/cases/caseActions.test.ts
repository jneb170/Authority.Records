// Every rule of caseActions.ts, each checked against what it guards (CaseDetails.razor and the commands' own rules).
import type { CurrentUser } from '../../auth/session';
import type { CaseClosureRequest, CaseDetail } from './api';
import {
  canAssessSolvability,
  canDoTask,
  canManageTask,
  canStrike,
  caseRoles,
  caseSteps,
  clearanceMayChange,
  closureAsks,
  offersExceptionalClearance,
} from './caseActions';
import { caseDetail } from './fixtures';

const user = (...permissions: string[]) => ({ userId: 'me', permissions }) as unknown as CurrentUser;
const supervisor = user('case.read', 'case.work', 'case.supervise');
const investigator = user('case.read', 'case.work');
const reader = user('case.read');

const request = (over: Partial<CaseClosureRequest> = {}): CaseClosureRequest =>
  ({
    id: 'r1',
    kind: 'Close',
    disposition: 'Unfounded',
    dispositionLabel: 'Unfounded',
    reason: 'No crime.',
    requestedByUserId: 'inv',
    requestedByName: 'Dana Whitfield',
    requestedAtUtc: '2026-11-26T10:00:00',
    outcome: 'Pending',
    ...over,
  }) as CaseClosureRequest;

const active = (primary: string, over: Partial<CaseDetail> = {}) =>
  caseDetail(over, { status: 'Active', primaryInvestigatorUserId: primary });
const waiting = (r: CaseClosureRequest, primary = 'inv', selfApprovalAllowed = false) =>
  active(primary, { approval: { pending: r, returned: null, selfApprovalAllowed } });

describe('who asks and who acts in one step', () => {
  it('the primary investigator asks, supervisor or not, unless the agency allows self-approval', () => {
    expect(caseRoles(investigator, active('me')).mustAsk).toBe(true);
    expect(caseRoles(supervisor, active('me')).mustAsk).toBe(true);
    const selfApproval = active('me', { approval: { pending: null, returned: null, selfApprovalAllowed: true } });
    expect(caseRoles(supervisor, selfApproval).mustAsk).toBe(false);
    expect(caseRoles(supervisor, active('inv')).mustAsk).toBe(false);
  });
});

describe('approving and returning a request', () => {
  it('is for a supervisor who neither works the case nor asked', () => {
    expect(caseSteps(supervisor, waiting(request()))).toEqual(expect.arrayContaining(['approve', 'returnRequest']));
    expect(caseSteps(supervisor, waiting(request(), 'me'))).not.toContain('approve');
    expect(caseSteps(supervisor, waiting(request({ requestedByUserId: 'me' })))).not.toContain('approve');
    expect(caseSteps(investigator, waiting(request()))).not.toContain('approve');
  });

  it("lets the case's own supervisor approve where the agency allows self-approval", () => {
    expect(caseSteps(supervisor, waiting(request({ requestedByUserId: 'me' }), 'me', true))).toContain('approve');
  });

  it('refuses a return only to whoever asked', () => {
    expect(caseSteps(supervisor, waiting(request(), 'me'))).toContain('returnRequest');
    expect(caseSteps(supervisor, waiting(request({ requestedByUserId: 'me' }), 'me', true))).not.toContain(
      'returnRequest',
    );
  });

  it('needs incident.clear to approve a request that carries an exceptional clearance', () => {
    const clears = waiting(request({ disposition: 'ClearedExceptionally', exceptionalClearanceCode: 'B' }));
    expect(caseSteps(supervisor, clears)).not.toContain('approve');
    // Sending it back needs neither (Case.ReturnClosureRequest).
    expect(caseSteps(supervisor, clears)).toContain('returnRequest');
    expect(caseSteps(user(...supervisor.permissions, 'incident.clear'), clears)).toContain('approve');
    // Approving clears the incident, which the server refuses a reader who sees the case only through its unit.
    expect(
      caseSteps(user(...supervisor.permissions, 'incident.clear'), { ...clears, incidentHidden: true }),
    ).not.toContain('approve');
  });

  it('needs arrest.read to approve a closure as "Cleared by arrest", and returns it without', () => {
    const byArrest = waiting(request({ disposition: 'ClearedByArrest', dispositionLabel: 'Cleared by arrest' }));
    // A supervisor whose role cannot read arrests: approving would tell them one is linked (EnsureMayChooseClearedByArrest).
    expect(caseSteps(supervisor, byArrest)).not.toContain('approve');
    expect(caseSteps(supervisor, byArrest)).toContain('returnRequest');
    expect(caseSteps(user(...supervisor.permissions, 'arrest.read'), byArrest)).toContain('approve');
    // Every other disposition needs no arrest.read.
    expect(caseSteps(supervisor, waiting(request()))).toContain('approve');
  });

  it('lets whoever asked, or the investigator, withdraw it, with case.work', () => {
    expect(caseSteps(investigator, waiting(request(), 'me'))).toContain('withdraw');
    expect(caseSteps(investigator, waiting(request({ requestedByUserId: 'me' }), 'inv'))).toContain('withdraw');
    expect(caseSteps(supervisor, waiting(request()))).not.toContain('withdraw');
    expect(caseSteps(user('case.read'), waiting(request(), 'me'))).not.toContain('withdraw');
  });

  it('takes Suspend and Close away while a request waits', () => {
    const steps = caseSteps(investigator, waiting(request(), 'me'));
    expect(steps).not.toContain('suspend');
    expect(steps).not.toContain('close');
  });
});

describe('screening and assigning', () => {
  const toScreen = caseDetail({}, { status: 'Unassigned', awaitingScreening: true });

  it('offers screening to a supervisor only, and Assign only once it is screened', () => {
    expect(caseSteps(supervisor, toScreen)).toEqual(expect.arrayContaining(['screenIn', 'screenOut']));
    expect(caseSteps(supervisor, toScreen)).not.toContain('assign');
    expect(caseSteps(investigator, toScreen)).not.toContain('screenIn');
    expect(caseSteps(supervisor, caseDetail({}, { status: 'Unassigned' }))).toContain('assign');
  });

  it('does not assign a suspended or closed case, and reopens it instead', () => {
    for (const status of ['Suspended', 'Closed']) {
      const steps = caseSteps(supervisor, caseDetail({}, { status, primaryInvestigatorUserId: 'inv' }));
      expect(steps).not.toContain('assign');
      expect(steps).toContain('reopen');
    }
    expect(
      caseSteps(investigator, caseDetail({}, { status: 'Closed', primaryInvestigatorUserId: 'me' })),
    ).not.toContain('reopen');
  });

  it('returns a worked case to the queue for a supervisor only', () => {
    expect(caseSteps(supervisor, active('inv'))).toContain('unassign');
    expect(caseSteps(supervisor, caseDetail({}, { status: 'Unassigned' }))).not.toContain('unassign');
    expect(caseSteps(investigator, active('me'))).not.toContain('unassign');
  });
});

describe('working the case', () => {
  it('lets the primary investigator and a supervisor change status, suspend and close a worked case', () => {
    for (const [who, primary] of [
      [investigator, 'me'],
      [supervisor, 'inv'],
    ] as const)
      expect(caseSteps(who, active(primary))).toEqual(expect.arrayContaining(['changeStatus', 'suspend', 'close']));
    expect(caseSteps(investigator, active('inv'))).toEqual([]);
  });

  it('needs case.work for every step on a case.work route, even for a supervisor', () => {
    const noWork = user('case.read', 'case.supervise');
    const steps = caseSteps(noWork, active('inv'));
    for (const step of ['logActivity', 'assignTask', 'changeStatus', 'suspend', 'close'])
      expect(steps).not.toContain(step);
    expect(steps).toContain('unassign');
  });

  it('closes an unassigned or suspended case but suspends only a worked one', () => {
    const unassigned = caseSteps(supervisor, caseDetail({}, { status: 'Unassigned' }));
    expect(unassigned).toContain('close');
    expect(unassigned).not.toContain('suspend');
    expect(unassigned).not.toContain('changeStatus');
    const suspended = caseSteps(supervisor, caseDetail({}, { status: 'Suspended', primaryInvestigatorUserId: 'inv' }));
    expect(suspended).toContain('close');
    expect(suspended).not.toContain('suspend');
  });

  it('logs on any case not closed, and assigns tasks only on an open one', () => {
    const suspended = caseSteps(investigator, caseDetail({}, { status: 'Suspended', primaryInvestigatorUserId: 'me' }));
    expect(suspended).toContain('logActivity');
    expect(suspended).not.toContain('assignTask');
    expect(caseSteps(investigator, caseDetail({}, { status: 'Closed', primaryInvestigatorUserId: 'me' }))).toEqual([]);
  });

  it('offers a reader nothing', () => {
    expect(caseSteps(reader, active('me'))).toEqual([]);
  });

  it('keeps the classic toolbar order', () => {
    expect(caseSteps(supervisor, active('inv'))).toEqual([
      'logActivity',
      'assignTask',
      'assign',
      'changeStatus',
      'unassign',
      'suspend',
      'close',
    ]);
  });
});

describe('the work items', () => {
  const task = (over: Partial<CaseDetail['tasks'][number]> = {}) =>
    ({ id: 't1', status: 'Open', assigneeUserId: 'x', assignedByUserId: 'y', ...over }) as CaseDetail['tasks'][number];
  const entry = (over: Partial<CaseDetail['activities'][number]> = {}) =>
    ({ id: 'a1', isStruck: false, performedByUserId: 'x', ...over }) as CaseDetail['activities'][number];

  it("lets a task's assignee mark it done, and whoever assigned it change or cancel it", () => {
    const d = active('inv');
    expect(canDoTask(investigator, d, task({ assigneeUserId: 'me' }))).toBe(true);
    expect(canManageTask(investigator, d, task({ assigneeUserId: 'me' }))).toBe(false);
    expect(canManageTask(investigator, d, task({ assignedByUserId: 'me' }))).toBe(true);
    expect(canDoTask(investigator, d, task())).toBe(false);
    expect(canDoTask(supervisor, d, task())).toBe(true);
    expect(canDoTask(investigator, active('me'), task())).toBe(true);
    expect(canDoTask(supervisor, d, task({ status: 'Done' }))).toBe(false);
    expect(canDoTask(user('case.read', 'case.supervise'), d, task())).toBe(false);
  });

  it("lets an entry's author or a supervisor strike it, once", () => {
    const d = active('inv');
    expect(canStrike(investigator, d, entry({ performedByUserId: 'me' }))).toBe(true);
    expect(canStrike(investigator, d, entry())).toBe(false);
    expect(canStrike(supervisor, d, entry())).toBe(true);
    expect(canStrike(supervisor, d, entry({ isStruck: true }))).toBe(false);
  });

  it('lets the reporting officer record the factors on a case not closed', () => {
    const reported = (status: string) =>
      caseDetail(
        {
          solvability: {
            current: null,
            earlier: [],
            suggested: null,
            suggestionReasons: null,
            weights: {},
            isWeighted: false,
            maxScore: 10,
            threshold: 0,
            reportedByUserId: 'me',
          },
        },
        { status, primaryInvestigatorUserId: 'inv' },
      );
    expect(canAssessSolvability(investigator, reported('Active'))).toBe(true);
    expect(canAssessSolvability(investigator, reported('Closed'))).toBe(false);
    expect(canAssessSolvability(investigator, active('inv'))).toBe(false);
  });
});

describe('"Cleared by exceptional means" on the Close step', () => {
  // The classic close form's rule (CaseClosureChoices.For and AsksForApproval), on the incident as the page read it.
  const open = { status: 'Open', isVoided: false, isDeleted: false };
  const clearer = user(...supervisor.permissions, 'incident.clear');

  it('is offered to a holder of incident.clear and to the primary investigator, who asks', () => {
    expect(offersExceptionalClearance(clearer, active('inv'), open)).toBe(true);
    expect(offersExceptionalClearance(investigator, active('me'), open)).toBe(true);
    expect(offersExceptionalClearance(supervisor, active('me'), open)).toBe(true);
    // A supervisor who neither clears nor works the case would be refused by the server: it is not offered.
    expect(offersExceptionalClearance(supervisor, active('inv'), open)).toBe(false);
  });

  it('is not offered on an incident that is voided, deleted or archived, nor before the incident is read', () => {
    expect(offersExceptionalClearance(clearer, active('inv'), { ...open, isVoided: true })).toBe(false);
    expect(offersExceptionalClearance(clearer, active('inv'), { ...open, status: 'Voided' })).toBe(false);
    expect(offersExceptionalClearance(clearer, active('inv'), { ...open, isDeleted: true })).toBe(false);
    expect(offersExceptionalClearance(investigator, active('me'), { ...open, status: 'Archived' })).toBe(false);
    expect(offersExceptionalClearance(clearer, active('inv'), undefined)).toBe(false);
    expect(clearanceMayChange({ status: 'Closed' })).toBe(true);
    expect(clearanceMayChange({ status: 'Draft', isVoided: false, isDeleted: false })).toBe(true);
  });

  it('is not offered to a reader who sees the case only through its unit, primary investigator or holder', () => {
    expect(offersExceptionalClearance(clearer, active('inv', { incidentHidden: true }), open)).toBe(false);
    expect(offersExceptionalClearance(investigator, active('me', { incidentHidden: true }), open)).toBe(false);
  });

  it('is asked for by a user who may not clear the incident, whatever the agency lets them do', () => {
    expect(closureAsks(false, 'ClearedExceptionally', false)).toBe(true);
    expect(closureAsks(false, 'ClearedExceptionally', true)).toBe(false);
    expect(closureAsks(true, 'ClearedExceptionally', true)).toBe(true);
    // Every other disposition follows the agency's approval setting alone.
    expect(closureAsks(false, 'Unfounded', false)).toBe(false);
    expect(closureAsks(true, 'Unfounded', true)).toBe(true);
  });
});
