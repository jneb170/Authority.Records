// The case's steps (Documents/specs/web-cases.md, "Steps"): a toolbar of what the user may do now (caseActions.ts),
// opening one form at a time in place, as the removed classic page did. Cases have no edit lock: each step is a command the
// server checks again (the investigator-or-supervisor rules, the agency's approval and screening settings), and its
// refusal is shown in its words, the form and its values kept. A step answers the case read back, which replaces the
// one on screen.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { zodResolver } from '@hookform/resolvers/zod';
import { useController, useForm, useWatch, type Control } from 'react-hook-form';
import { z } from 'zod';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { CheckboxField, SelectField } from '../../components/fields';
import {
  applyServerErrors,
  ErrorSummary,
  fieldId,
  Form,
  FormDateTimeField,
  FormTextField,
  serverFieldKey,
} from '../../components/form';
import { claimFocus } from '../../layout/focusHeading';
import { picklistQuery } from '../../api/lookups';
import { incidentKeys } from '../incidents/api';
import { nibrsCodeListsQuery } from '../incidents/nibrs/api';
import {
  assigneesQuery,
  caseKeys,
  caseloadQuery,
  caseStepRoutes,
  caseWorkRoutes,
  incidentNarrativesQuery,
  unitsQuery,
  type CaseDetail,
} from './api';
import {
  caseRoles,
  caseSteps,
  closureAsks,
  mayClearIncident,
  offersExceptionalClearance,
  type CaseStep,
  type IncidentState,
} from './caseActions';
import {
  clearedExceptionally,
  closeChoices,
  factorLabel,
  prosecutionDeclined,
  screeningDeclineReasons,
  statusLabel,
  suspensionReasons,
  victimNotificationMethods,
  workingStatuses,
  type CodeLabel,
} from './caseCodes';
import {
  addDays,
  checkPerformed,
  needsOccurrence,
  nowLocal,
  performedIso,
  type Occurrence,
  type TimeModes,
} from './performedAt';
import { formatAgencyDate } from './caseTime';
import styles from './caseScreen.module.css';

/** Case.MaxReasonLength: every note, reason and explanation a step takes (the commands' validators). */
export const reasonMaxLength = 1000;

/** What every step's form holds; each step uses the fields it needs. */
export interface StepValues {
  /** The investigator, or a task's assignee. */
  investigator: string;
  unit: string;
  status: string;
  code: string;
  victim: string;
  text: string;
  /** An activity or task type: a CaseActivityType picklist value. */
  type: string;
  /** "Done on", as the agency's wall clock ("2026-11-27T09:15"). */
  when: string;
  /** Which of a repeated hour "done on" means, where the agency asks. */
  whenChoice: Occurrence;
  /** The narrative on the incident that records the work (optional). */
  narrative: string;
  /** A task's due date, an agency date ("2026-12-04"). */
  due: string;
  /** "Cleared by exceptional means": how the incident was cleared (NIBRS DE 4, A to E). */
  clearance: string;
  /** The date it was cleared (DE 5), an agency date. */
  clearedOn: string;
  /** The user confirms the four conditions of an exceptional clearance. */
  conditionsMet: boolean;
}

/** The agency's zone and clock-change settings, for "done on". */
export interface StepContext {
  zone: string;
  modes: TimeModes;
}

export interface StepSpec {
  /** The button's label, and the form's heading. */
  label: string;
  /** What the step does, as the classic page says it. */
  help: string;
  submit: string;
  fields: (keyof StepValues)[];
  /** The fields the server refuses empty, with their messages (the commands' validators). */
  required: Partial<Record<keyof StepValues, string>>;
  /** The label of the text field, when the step has one. */
  textLabel?: string;
  /** The text field's length, when it is not Case.MaxReasonLength. */
  textMax?: number;
  /** The type field's label ("Activity", "Task"). */
  typeLabel?: string;
  /** The investigator field's label, when it is someone else ("For", a task's assignee). */
  investigatorLabel?: string;
  codeLabel?: string;
  /** The help and the submit button for the code chosen, when they depend on it (a Close that asks or does). */
  byCode?: (code: string) => Pick<StepSpec, 'help' | 'submit'>;
}

/** The exceptional clearance the Close step offers: whether the user may clear the incident themselves. */
export interface ClearanceOffer {
  canClear: boolean;
}

/**
 * The labels and rules of each step (the classic case page's ActionLabel, ActionHelp and forms), for the user's role.
 * `clearance` is set when the Close step offers "Cleared by exceptional means" (caseActions.offersExceptionalClearance).
 */
export function stepSpec(
  step: CaseStep,
  detail: CaseDetail,
  mustAsk: boolean,
  clearance?: ClearanceOffer,
): StepSpec | undefined {
  const kind = detail.approval?.pending?.kind === 'Suspend' ? 'suspension' : 'closure';
  switch (step) {
    case 'approve':
      return {
        label: `Approve ${kind}`,
        help: `The case is ${kind === 'suspension' ? 'suspended' : 'closed'} as asked. The note is kept in the history.`,
        submit: `Approve ${kind}`,
        fields: ['text'],
        required: {},
        textLabel: 'Note (optional)',
      };
    case 'returnRequest':
      return {
        label: 'Return request',
        help: 'The case stays open with the investigator, who sees your note on the case and in their list.',
        submit: 'Return to investigator',
        fields: ['text'],
        required: { text: 'Say what still has to be done.' },
        textLabel: 'What still has to be done',
      };
    case 'withdraw':
      return {
        label: 'Withdraw request',
        help: 'The request is withdrawn and the case stays open. You can ask again later.',
        submit: 'Withdraw request',
        fields: [],
        required: {},
      };
    case 'logActivity':
      return {
        label: 'Log activity',
        help: 'Record a piece of work on the case: an interview, a canvass, a records request, a lab submission. Put a full account in a supplement.',
        submit: 'Log activity',
        fields: ['type', 'when', 'narrative', 'text'],
        required: { type: 'Choose the type of activity.', text: 'Describe what was done.' },
        textLabel: 'Summary',
        textMax: activityMaxLength,
        typeLabel: 'Activity',
      };
    case 'assignTask':
      return {
        label: 'Assign task',
        help: `Give ${detail.incidentHidden ? 'a colleague' : 'yourself or a colleague'} a piece of work with a due date. It is overdue from the day after.`,
        submit: 'Assign task',
        fields: ['type', 'investigator', 'due', 'text'],
        required: {
          type: 'Choose the type of task.',
          investigator: 'Choose who is to do the task.',
          due: 'Choose the due date.',
          text: 'Say what is to be done.',
        },
        textLabel: 'What to do',
        textMax: instructionsMaxLength,
        typeLabel: 'Task',
        investigatorLabel: 'For',
      };
    case 'screenIn':
      return {
        label: 'Screen in',
        help: 'Accept the case for follow-up. Choose an investigator now, or leave it to wait in the unassigned queue.',
        submit: 'Screen in',
        fields: ['investigator', 'unit', 'text'],
        required: {},
        textLabel: 'Note (optional)',
      };
    case 'screenOut':
      return {
        label: "Don't assign",
        help: 'The case is closed at intake, not assigned for follow-up. It can be reopened if something new turns up.',
        submit: 'Close at intake',
        fields: ['code', 'victim', 'text'],
        required: {
          code: 'Choose why the case is not being assigned.',
          text: 'Explain why the case is not being assigned.',
        },
        codeLabel: 'Why not',
        textLabel: 'Explanation',
      };
    case 'assign': {
      const reassign = Boolean(detail.summary.primaryInvestigatorUserId);
      return {
        label: reassign ? 'Reassign' : 'Assign',
        help: reassign
          ? "The new investigator takes over the case and the previous one's open tasks."
          : 'The investigator becomes accountable for the case.',
        submit: reassign ? 'Reassign' : 'Assign',
        fields: ['investigator', 'unit', 'text'],
        required: { investigator: 'Choose the investigator to assign.' },
        textLabel: 'Note (optional)',
      };
    }
    case 'changeStatus':
      return {
        label: 'Change status',
        help: 'Where the work stands now. Suspending, closing and reopening are their own steps.',
        submit: 'Change status',
        fields: ['status', 'text'],
        required: { status: 'Choose the new status.' },
        textLabel: 'Note (optional)',
      };
    case 'unassign':
      return {
        label: 'Return to queue',
        help: 'The case goes back to the unassigned queue for someone else to take.',
        submit: 'Return to queue',
        fields: ['text'],
        required: { text: 'Say why the case is being returned to the queue.' },
        textLabel: 'Reason',
      };
    case 'suspend':
      return {
        label: mustAsk ? 'Ask to suspend' : 'Suspend',
        help: mustAsk
          ? 'A supervisor approves the suspension. The case stays on your list until they decide.'
          : 'No workable leads: the case stops being worked and can be reopened.',
        submit: mustAsk ? 'Send for approval' : 'Suspend case',
        fields: ['code', 'text'],
        required: {
          code: 'Choose a suspension reason.',
          text: 'Describe what was done before suspending the case.',
        },
        codeLabel: 'Suspension reason',
        textLabel: 'Explanation',
      };
    case 'close': {
      // "Cleared by exceptional means" chosen by a user who may not clear the incident is asked for, whatever the
      // agency's approval setting: a holder of incident.clear approves it (CaseClosureChoices.AsksForApproval).
      const clears = clearance
        ? ' Only "Cleared by exceptional means" also clears the incident in NIBRS (DE 4 and DE 5).'
        : '';
      const words = (code: string) =>
        closureAsks(mustAsk, code, clearance?.canClear === true)
          ? {
              help: mustAsk
                ? `A supervisor approves the closure. The case stays on your list until they decide.${clears}`
                : '"Cleared by exceptional means" clears the incident, so a supervisor who holds the clearance permission approves it. The case stays on your list until they decide.',
              submit: 'Send for approval',
            }
          : {
              help: `The work on the case has ended. A closed case can be reopened by a supervisor.${clears}`,
              submit: 'Close case',
            };
      return {
        label: mustAsk ? 'Ask to close' : 'Close case',
        ...words(''),
        byCode: words,
        fields: clearance ? ['code', 'clearance', 'text'] : ['code', 'text'],
        required: { code: 'Choose the disposition.', text: 'Describe the outcome before closing the case.' },
        codeLabel: 'Disposition',
        textLabel: 'Explanation',
      };
    }
    case 'reopen':
      return {
        label: 'Reopen',
        help: 'The case is worked again by its investigator, or waits in the unassigned queue.',
        submit: 'Reopen case',
        fields: ['text'],
        required: { text: 'Say why the case is being reopened.' },
        textLabel: 'Reason',
      };
    default:
      return undefined;
  }
}

/** CaseActivity.MaxSummaryLength and CaseTask.MaxInstructionsLength (LogCaseActivityValidator, AssignCaseTaskValidator). */
export const activityMaxLength = 2000;
export const instructionsMaxLength = 500;
/** CaseTask.MaxDaysAhead. */
export const taskMaxDaysAhead = 366;

/**
 * The Zod schema of a step's form: what the validators refuse empty, the lengths (Case.MaxReasonLength unless the step
 * says otherwise), "done on" against the agency's clock, and a due date not before today, as the classic form.
 */
export function stepSchema(spec: StepSpec, ctx: StepContext, today: string, keepDue?: string) {
  const field = (name: keyof StepValues, max = reasonMaxLength) => {
    const message = spec.required[name];
    const base = z.string().max(max, `At most ${max} characters.`);
    return message ? base.refine((v) => v.trim().length > 0, message) : base;
  };
  return z
    .object({
      investigator: field('investigator'),
      unit: field('unit'),
      status: field('status'),
      code: field('code'),
      victim: field('victim'),
      text: field('text', spec.textMax),
      type: field('type'),
      when: z.string(),
      whenChoice: z.enum(['', 'earlier', 'later']),
      narrative: z.string(),
      // CaseTask.EnsureDueOn: not before today nor more than a year ahead, checked only when the date changes, so an
      // overdue task can be handed to someone else as it is (CaseTask.Change).
      due: field('due')
        .refine((v) => !v || v === keepDue || v >= today, 'The due date cannot be in the past.')
        .refine((v) => !v || v === keepDue || v <= addDays(today, taskMaxDaysAhead), 'At most a year ahead.'),
      clearance: z.string(),
      clearedOn: z.string(),
      conditionsMet: z.boolean(),
    })
    .superRefine((v, issues) => {
      // The exceptional clearance, as the close and request-closure validators check it (CaseClearanceValidation), and
      // its date not after the agency's today, as the server refuses it (DE 5, error 105).
      if (spec.fields.includes('clearance') && v.code === clearedExceptionally) {
        const add = (path: keyof StepValues, message: string) =>
          issues.addIssue({ code: 'custom', path: [path], message });
        if (!v.clearance) add('clearance', 'Choose how the incident was cleared exceptionally: A to E.');
        if (!v.clearedOn) add('clearedOn', 'Enter the date the incident was cleared.');
        else if (v.clearedOn > today)
          add('clearedOn', "The date the incident was cleared can't be after today (DE 5).");
        if (!v.conditionsMet) add('conditionsMet', 'Confirm all four conditions for an exceptional clearance.');
      }
      if (!spec.fields.includes('when')) return;
      const wrong = checkPerformed(v.when, v.whenChoice, ctx.zone, ctx.modes);
      if (wrong) issues.addIssue({ code: 'custom', path: [wrong.field], message: wrong.message });
    });
}

/** The validators' property names, on the form's fields. */
const serverFields: Record<string, keyof StepValues> = {
  investigatoruserid: 'investigator',
  unitid: 'unit',
  status: 'status',
  suspensionreason: 'code',
  disposition: 'code',
  declinereason: 'code',
  victimnotifiedby: 'victim',
  reason: 'text',
  note: 'text',
  explanation: 'text',
  summary: 'text',
  instructions: 'text',
  typecode: 'type',
  performedat: 'when',
  performedonutc: 'when',
  narrativeid: 'narrative',
  assigneeuserid: 'investigator',
  dueon: 'due',
  // The exceptional clearance's (CaseClearanceValidation): ExceptionalClearance when none is sent, else the
  // clearance's own properties, by their own names (CaseApiTests pins them). No other step's validator uses these.
  exceptionalclearance: 'clearance',
  code: 'clearance',
  date: 'clearedOn',
  conditionsconfirmed: 'conditionsMet',
};

/** The form field a validator's property name lands on. */
const serverField = (name: string) => serverFields[serverFieldKey(name)];

/** Every field empty. */
export const blankValues = (): StepValues => ({
  investigator: '',
  unit: '',
  status: '',
  code: '',
  victim: '',
  text: '',
  type: '',
  when: '',
  whenChoice: '',
  narrative: '',
  due: '',
  clearance: '',
  clearedOn: '',
  conditionsMet: false,
});

/**
 * The values a step's form opens with (the classic page's StartAction). `offersClearance`: the Close step offers
 * "Cleared by exceptional means", whose date starts at the agency's today.
 */
export function initialValues(
  step: CaseStep,
  detail: CaseDetail,
  userId: string,
  ctx: StepContext,
  offersClearance = false,
): StepValues {
  const s = detail.summary;
  const values: StepValues = { ...blankValues(), unit: s.assignedUnitId ?? '' };
  if (step === 'close') values.clearedOn = detail.today;
  // Work is logged as done now; a task is for the investigator (or the user), due in a week.
  if (step === 'logActivity') values.when = nowLocal(ctx.zone);
  if (step === 'assignTask') {
    // Not the user who sees the case only through its unit: naming themselves would open the incident (refused).
    values.investigator = s.primaryInvestigatorUserId ?? (detail.incidentHidden ? '' : userId);
    values.due = addDays(detail.today, 7);
  }
  // Asking again after a return starts from what was asked before.
  const returned = detail.approval?.returned;
  if (
    returned &&
    ((step === 'suspend' && returned.kind === 'Suspend') || (step === 'close' && returned.kind === 'Close'))
  )
    return {
      ...values,
      // A code the form no longer offers (an arrest unlinked since, a clearance the user may no longer ask for) is not
      // kept. The clearance asked for comes back with its reason and date; its conditions are confirmed again.
      code: codeOptions(step, detail, offersClearance).some((c) => c.code === returned.disposition)
        ? returned.disposition
        : '',
      text: returned.reason,
      ...(returned.exceptionalClearanceCode
        ? {
            clearance: returned.exceptionalClearanceCode,
            clearedOn: returned.exceptionalClearanceDate ?? detail.today,
          }
        : {}),
    };
  if (step === 'changeStatus') values.status = workingStatuses.find((w) => w !== s.status) ?? '';
  return values;
}

/** The request each step sends, typed by its route. */
export async function sendStep(
  step: CaseStep,
  detail: CaseDetail,
  v: StepValues,
  mustAsk: boolean,
  ctx: StepContext,
  /** For approve and return: the request the form was opened on, as it was then (another one now is a 409). */
  requestId = '',
): Promise<CaseDetail | undefined> {
  const caseId = detail.summary.id;
  const blank = (x: string) => (x.trim() ? x.trim() : null);
  switch (step) {
    case 'approve':
      return caseStepRoutes.approve(caseId, { requestId, note: blank(v.text) });
    case 'returnRequest':
      return caseStepRoutes.returnRequest(caseId, { requestId, note: v.text.trim() });
    case 'withdraw':
      return caseStepRoutes.withdraw(caseId);
    case 'screenIn':
      return caseStepRoutes.screenIn(caseId, {
        unitId: blank(v.unit),
        investigatorUserId: blank(v.investigator),
        reason: blank(v.text),
      });
    case 'screenOut':
      return caseStepRoutes.screenOut(caseId, {
        declineReason: v.code,
        explanation: v.text.trim(),
        victimNotifiedBy: blank(v.victim),
      });
    case 'assign':
      return caseStepRoutes.assign(caseId, {
        investigatorUserId: v.investigator,
        unitId: blank(v.unit),
        reason: blank(v.text),
      });
    case 'changeStatus':
      return caseStepRoutes.status(caseId, {
        status: v.status as 'Active' | 'PendingLab' | 'PendingWarrant' | 'PendingProsecution',
        reason: blank(v.text),
      });
    case 'unassign':
      return caseStepRoutes.unassign(caseId, { reason: v.text.trim() });
    case 'suspend':
      return (mustAsk ? caseStepRoutes.requestSuspension : caseStepRoutes.suspend)(caseId, {
        suspensionReason: v.code,
        reason: v.text.trim(),
      });
    case 'close':
      // "Cleared by exceptional means" carries the clearance (NIBRS DE 4 and DE 5); no other disposition carries one.
      return (mustAsk ? caseStepRoutes.requestClosure : caseStepRoutes.close)(caseId, {
        disposition: v.code,
        reason: v.text.trim(),
        ...(v.code === clearedExceptionally
          ? { exceptionalClearance: { code: v.clearance, date: v.clearedOn, conditionsConfirmed: v.conditionsMet } }
          : {}),
      });
    case 'reopen':
      return caseStepRoutes.reopen(caseId, { reason: v.text.trim() });
    case 'logActivity':
      await caseWorkRoutes.logActivity(caseId, {
        typeCode: v.type,
        performedAt: performedIso(v.when, v.whenChoice, ctx.zone, ctx.modes) ?? null,
        summary: v.text.trim(),
        narrativeId: blank(v.narrative),
      });
      return undefined;
    case 'assignTask':
      await caseWorkRoutes.assignTask(caseId, {
        typeCode: v.type,
        instructions: v.text.trim(),
        assigneeUserId: v.investigator,
        dueOn: v.due,
      });
      return undefined;
    default:
      throw new Error(`Not a case step: ${step}`);
  }
}

/** What the page says once a step is taken (CaseDetails.razor, SubmitActionAsync). */
export function doneMessage(step: CaseStep, detail: CaseDetail, v: StepValues, mustAsk: boolean, userId = ''): string {
  switch (step) {
    case 'approve':
      return detail.approval?.pending?.kind === 'Suspend'
        ? 'Suspension approved. The case is suspended.'
        : 'Closure approved. The case is closed.';
    case 'returnRequest':
      return 'Request returned to the investigator with your note.';
    case 'withdraw':
      return 'Request withdrawn.';
    case 'screenIn':
      return v.investigator
        ? 'Screened in and assigned.'
        : 'Screened in. The case waits in the unassigned queue for an investigator.';
    case 'screenOut':
      return v.victim
        ? 'Screened out and closed at intake. The victim notification is in the activity log.'
        : 'Screened out and closed at intake. Remember to tell the victim and log the contact.';
    case 'assign':
      return detail.summary.primaryInvestigatorUserId ? 'Case reassigned.' : 'Case assigned.';
    case 'changeStatus':
      return `Status changed to ${statusLabel(v.status)}.`;
    case 'unassign':
      return 'Case returned to the unassigned queue.';
    case 'suspend':
      return mustAsk
        ? 'Suspension sent for approval. The case stays on your list until a supervisor decides.'
        : 'Case suspended.';
    case 'close':
      return mustAsk
        ? 'Closure sent for approval. The case stays on your list until a supervisor decides.'
        : 'Case closed.';
    case 'reopen':
      return 'Case reopened.';
    case 'logActivity':
      return 'Activity logged.';
    case 'assignTask':
      return v.investigator === userId ? 'Task added to your list.' : 'Task assigned.';
    default:
      return 'Done.';
  }
}

export function CaseSteps({
  detail,
  user,
  ctx,
  incident,
  incidentPending = false,
}: {
  detail: CaseDetail;
  user: CurrentUser;
  ctx: StepContext;
  /** The case's incident as the page read it, for whether its exceptional clearance may still change; unread, none. */
  incident?: IncidentState | undefined;
  /**
   * The page is still reading the incident: the Close step waits for it, since whether it offers "Cleared by
   * exceptional means" (and so keeps a returned request's) turns on the incident, and its form opens with its values once.
   */
  incidentPending?: boolean;
}) {
  const roles = caseRoles(user, detail);
  const steps = caseSteps(user, detail);
  // "Cleared by exceptional means" on the Close step, and whether this user clears in one step or asks.
  const canClear = mayClearIncident(user, detail);
  const clearance = offersExceptionalClearance(user, detail, incident) ? { canClear } : undefined;
  // The step goes to a supervisor as a request: a Close asks by the disposition chosen too.
  const asks = (step: CaseStep, values: StepValues) =>
    step === 'close' ? closureAsks(roles.mustAsk, values.code, canClear) : roles.mustAsk;
  const queryClient = useQueryClient();
  // The step open, and for approve and return the request it was opened on: the form decides that one, not whatever
  // a later read shows (a request withdrawn and asked again while the form was open).
  const [open, setOpen] = useState<{ step: CaseStep; requestId: string }>();
  const [done, setDone] = useState<string>();
  const [notice, setNotice] = useState<string>();
  const [withdrawing, setWithdrawing] = useState(false);
  const [withdrawProblem, setWithdrawProblem] = useState<unknown>();
  // What the open form has typed, and the step pressed while it had some: switching asks before it is dropped.
  const dirty = useRef(false);
  // The open form is sending: the read its own step brings back (the step gone, the request decided) is not a change
  // made by someone else.
  const sending = useRef(false);
  // The same, as state, so the check below runs again when the send ends: a send that fails after the case changed
  // under it must not leave the form open on the old step or request.
  const [sendingNow, setSendingNow] = useState(false);
  // The last send was refused as a 409, and the request and step the case showed then: the form stays, with the
  // server's words, while the case still shows the same; a later read that differs closes it as any other.
  const conflicted = useRef<{ pendingId: string; offered: boolean } | undefined>(undefined);
  const latest = useRef({ pendingId: '', offered: true });
  const [switchTo, setSwitchTo] = useState<CaseStep | null>();
  const buttons = useRef(new Map<CaseStep, HTMLButtonElement | null>());
  const doneRef = useRef<HTMLDivElement>(null);

  // The message takes the focus once it is on the page: the step's button may be gone with the step.
  useEffect(() => {
    if (done) claimFocus(doneRef.current);
  }, [done]);

  // A read that takes the open step away, or shows another request than the one the form decides, closes it and says so.
  const pendingId = detail.approval?.pending?.id ?? '';
  const stale =
    open !== undefined &&
    (!steps.includes(open.step) ||
      ((open.step === 'approve' || open.step === 'returnRequest') && pendingId !== open.requestId));
  const offered = open ? steps.includes(open.step) : true;
  useEffect(() => {
    latest.current = { pendingId, offered };
  });
  useEffect(() => {
    if (!stale) {
      // Nothing is stale: a 409's hold is over, so a later loss of the step closes the form as usual.
      conflicted.current = undefined;
      return;
    }
    if (sendingNow || sending.current) return;
    const kept = conflicted.current;
    if (kept && kept.pendingId === pendingId && kept.offered === offered) return;
    conflicted.current = undefined;
    setOpen(undefined);
    dirty.current = false;
    setNotice(
      pendingId
        ? 'The request changed while the form was open: another one is waiting now. Read it before you decide.'
        : 'The case changed while the form was open, and that step is no longer offered.',
    );
  }, [stale, pendingId, sendingNow, offered]);

  const start = (step: CaseStep | null) => {
    setDone(undefined);
    setNotice(undefined);
    dirty.current = false;
    conflicted.current = undefined;
    if (step === 'withdraw') {
      setOpen(undefined);
      setWithdrawProblem(undefined);
      setWithdrawing(true);
    } else setOpen(step ? { step, requestId: pendingId } : undefined);
  };
  const press = (step: CaseStep) => {
    const next = open?.step === step ? null : step;
    if (dirty.current) setSwitchTo(next);
    else start(next);
  };
  // One withdrawal at a time: a second press while the first is on its way sends nothing.
  const withdrawSent = useRef(false);
  const withdraw = async () => {
    if (withdrawSent.current) return;
    withdrawSent.current = true;
    setWithdrawProblem(undefined);
    try {
      const answer = await caseStepRoutes.withdraw(detail.summary.id);
      if (answer) queryClient.setQueryData(caseKeys.detail(detail.summary.id), answer);
      await afterCaseChange(queryClient, detail.summary.id, !answer);
      setWithdrawing(false);
      setDone('Request withdrawn.');
    } catch (e) {
      setWithdrawing(false);
      setWithdrawProblem(e);
    } finally {
      withdrawSent.current = false;
    }
  };

  const openSpec = open ? stepSpec(open.step, detail, roles.mustAsk, clearance) : undefined;
  if (steps.length === 0 && !done && !notice && withdrawProblem === undefined) return null;
  return (
    <section className={styles.steps} aria-label="Case steps">
      {done && (
        <div ref={doneRef} tabIndex={-1} className={styles.stepDone}>
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done}
          </StatusMessage>
        </div>
      )}
      {notice && (
        <StatusMessage kind="warning" dismissible onDismiss={() => setNotice(undefined)}>
          {notice}
        </StatusMessage>
      )}
      {withdrawProblem !== undefined && (
        <ProblemMessage
          error={withdrawProblem}
          action="Could not withdraw the request"
          onDismiss={() => setWithdrawProblem(undefined)}
        />
      )}
      {steps.length > 0 && (
        <div role="toolbar" aria-label="Case actions" className={styles.toolbar}>
          {steps.map((s) => {
            const spec = stepSpec(s, detail, roles.mustAsk, clearance);
            if (!spec) return null;
            const isOpen = open?.step === s;
            return (
              <Button
                key={s}
                ref={(el: HTMLButtonElement | null) => {
                  buttons.current.set(s, el);
                }}
                variant={isOpen ? 'primary' : 'secondary'}
                aria-expanded={s === 'withdraw' ? undefined : isOpen}
                aria-controls={isOpen ? `case-step-${s}` : undefined}
                isDisabled={s === 'close' && incidentPending}
                onPress={() => press(s)}
              >
                {spec.label}
              </Button>
            );
          })}
        </div>
      )}
      {openSpec && open && (
        <StepForm
          key={`${open.step}-${detail.summary.id}-${open.requestId}`}
          formId={`case-step-${open.step}`}
          spec={openSpec}
          detail={detail}
          user={user}
          ctx={ctx}
          initial={initialValues(open.step, detail, user.userId, ctx, clearance !== undefined)}
          codes={codeOptions(open.step, detail, clearance !== undefined)}
          warnings={<StepWarnings step={open.step} detail={detail} />}
          send={async (values) => {
            const answer = await sendStep(open.step, detail, values, asks(open.step, values), ctx, open.requestId);
            // A closure that clears the incident exceptionally changes the incident: its NIBRS view and its read by
            // number are read anew wherever they are next shown.
            if (
              (open.step === 'close' && values.code === clearedExceptionally) ||
              (open.step === 'approve' && detail.approval?.pending?.exceptionalClearanceCode)
            )
              await Promise.all([
                queryClient.invalidateQueries({ queryKey: incidentKeys.detail(detail.summary.incidentId) }),
                queryClient.invalidateQueries({
                  queryKey: ['incidents', 'by-number', detail.summary.incidentRecordNumber],
                }),
              ]);
            return answer;
          }}
          done={(values) => doneMessage(open.step, detail, values, asks(open.step, values), user.userId)}
          onDirtyChange={(d) => {
            dirty.current = d;
          }}
          onSendingChange={(b) => {
            sending.current = b;
            if (b) conflicted.current = undefined;
            setSendingNow(b);
          }}
          onConflict={() => {
            conflicted.current = { ...latest.current };
          }}
          onCancel={() => {
            const was = open.step;
            dirty.current = false;
            setOpen(undefined);
            buttons.current.get(was)?.focus();
          }}
          onDone={(message) => {
            dirty.current = false;
            sending.current = false;
            setSendingNow(false);
            setOpen(undefined);
            setDone(message);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={withdrawing}
        title="Withdraw the request?"
        confirmLabel="Withdraw request"
        cancelLabel="Keep it"
        onCancel={() => setWithdrawing(false)}
        onConfirm={() => void withdraw()}
      >
        The request to {detail.approval?.pending?.kind === 'Suspend' ? 'suspend' : 'close'} the case is withdrawn and
        the case stays open. You can ask again later.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={switchTo !== undefined}
        title="Discard what you typed?"
        confirmLabel="Discard"
        cancelLabel="Keep typing"
        onCancel={() => setSwitchTo(undefined)}
        onConfirm={() => {
          const next = switchTo ?? null;
          setSwitchTo(undefined);
          start(next);
        }}
      >
        The open form has not been sent.
      </ConfirmDialog>
    </section>
  );
}

export interface StepFormProps {
  formId: string;
  ctx: StepContext;
  spec: StepSpec;
  detail: CaseDetail;
  user: CurrentUser;
  initial: StepValues;
  /** The choices of the form's code field, when it has one. */
  codes?: CodeLabel[];
  /** What to warn about before the step is taken. */
  warnings?: ReactNode;
  /** Sends the step: the case read back, or undefined when the answer carries none (then the case is read again). */
  send: (values: StepValues) => Promise<CaseDetail | undefined>;
  /** What the page says once it is done. */
  done: (values: StepValues) => string;
  /** The form's heading: h2 for a step of the case, h3 for one on an item of a section (a task, an entry). */
  headingLevel?: 2 | 3;
  /** A due date the form opened with, which may stay as it is even if it has passed (a task's change). */
  keepDue?: string;
  /** Told whenever the form gains or loses typed text, so whoever opened it can ask before closing it. */
  onDirtyChange?: (dirty: boolean) => void;
  /** Told when a send starts and when it fails (a send that succeeds ends in onDone). */
  onSendingChange?: (sending: boolean) => void;
  /** The send was refused as a 409 `concurrency`. */
  onConflict?: () => void;
  onCancel: () => void;
  onDone: (message: string) => void;
}

/**
 * One step's form, for a step of the case or one on an item (a task, an activity entry): its fields from the spec, the
 * client checks, the server's errors on their fields, the send, and what it makes stale.
 */
export function StepForm({
  formId,
  spec,
  detail,
  user,
  ctx,
  initial,
  codes = [],
  warnings,
  send,
  done,
  headingLevel = 2,
  keepDue,
  onDirtyChange,
  onSendingChange,
  onConflict,
  onCancel,
  onDone,
}: StepFormProps) {
  const queryClient = useQueryClient();
  const caseId = detail.summary.id;
  const form = useForm<StepValues>({
    defaultValues: initial,
    resolver: zodResolver(stepSchema(spec, ctx, detail.today, keepDue)),
    shouldFocusError: false,
  });
  const { control, handleSubmit, formState } = form;
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [sending, setSending] = useState(false);

  // Leaving with something typed asks first (frontend-conventions, "Unsaved changes"), but not while it is sent. It
  // counts as unsaved until saved, sending included: a refusal of the send must not restart the page over it (D17).
  const unsaved = formState.isDirty && !sending;
  useEffect(() => onDirtyChange?.(formState.isDirty), [formState.isDirty, onDirtyChange]);
  useEffect(() => onSendingChange?.(sending), [sending, onSendingChange]);
  const blocker = useUnsavedGuard(formState.isDirty, { shouldBlock: () => unsaved, beforeUnload: () => unsaved });

  // The form's first field takes the focus when it opens (claimFocus, so the page heading does not take it back).
  const first = spec.fields[0];
  useEffect(() => {
    claimFocus(document.getElementById(first ? fieldId(formId, first) : `${formId}-submit`));
  }, [first, formId]);

  const submit = handleSubmit(async (values) => {
    setProblem(undefined);
    setUnplaced([]);
    setSending(true);
    try {
      const answer = await send(values);
      if (answer) queryClient.setQueryData(caseKeys.detail(caseId), answer);
      await afterCaseChange(queryClient, caseId, !answer);
      onDone(done(values));
    } catch (e) {
      setSending(false);
      const placed = applyServerErrors(e, form, serverField);
      if (placed.handled) setUnplaced(placed.unplaced);
      else setProblem(e);
      // Someone changed the case meanwhile (for an approval or a return, the request waiting is no longer the one on
      // screen): read it again; the form and its values stay, and the server's words say what happened.
      if (isProblem(e, ProblemCodes.concurrency)) {
        onConflict?.();
        void queryClient.invalidateQueries({ queryKey: caseKeys.detail(caseId) });
      }
    }
  });

  const labels: Partial<Record<keyof StepValues, string>> = {
    investigator: 'Investigator',
    unit: 'Unit',
    status: 'New status',
    code: spec.codeLabel,
    victim: 'Victim told',
    text: spec.textLabel,
    type: spec.typeLabel,
    when: 'Done on',
    whenChoice: 'Which occurrence',
    narrative: 'Supplement',
    due: 'Due by',
    clearance: 'Reason (DE 4)',
    clearedOn: 'Cleared on (DE 5)',
    conditionsMet: 'The four conditions',
  };
  const when = useWatch({ control, name: 'when' });
  const code = useWatch({ control, name: 'code' });
  // The help and the submit button follow the code chosen where they depend on it: a Close as cleared by exceptional
  // means goes to a supervisor when the user may not clear the incident.
  const { help, submit: submitLabel } = spec.byCode?.(code) ?? spec;
  const Heading = headingLevel === 3 ? 'h3' : 'h2';

  return (
    <section id={formId} className={styles.card} aria-labelledby={`${formId}-title`}>
      <Heading id={`${formId}-title`} className={styles.cardTitle}>
        {spec.label}
      </Heading>
      <p className={styles.cardLead}>{help}</p>
      {warnings}
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={labels}
        other={unplaced}
        submitCount={formState.submitCount}
      />
      <Form id={`${formId}-form`} label={spec.label} onSubmit={(e) => void submit(e)} className={styles.stepForm}>
        {spec.fields.includes('type') && (
          <TypeField formId={formId} control={control} label={spec.typeLabel ?? 'Type'} />
        )}
        {spec.fields.includes('investigator') && (
          <InvestigatorField
            label={spec.investigatorLabel}
            formId={formId}
            control={control}
            isRequired={Boolean(spec.required.investigator)}
            user={user}
            leaveOut={detail.incidentHidden && initial.investigator !== user.userId ? user.userId : undefined}
          />
        )}
        {spec.fields.includes('unit') && <UnitField formId={formId} control={control} user={user} />}
        {spec.fields.includes('when') && (
          <>
            <FormDateTimeField
              formId={formId}
              control={control}
              name="when"
              timeZone={ctx.zone}
              label="Done on"
              isRequired
              description={`On the agency's clock (${ctx.zone}). Not in the future.`}
            />
            {needsOccurrence(when, ctx.zone, ctx.modes) && (
              <CodeField
                formId={formId}
                control={control}
                name="whenChoice"
                label="Which occurrence"
                isRequired
                description="The clocks went back at this hour, so it happened twice."
                options={[
                  { code: 'earlier', label: 'The first (daylight time)' },
                  { code: 'later', label: 'The second (standard time)' },
                ]}
              />
            )}
          </>
        )}
        {spec.fields.includes('narrative') && (
          <NarrativeField
            formId={formId}
            control={control}
            user={user}
            incidentId={detail.summary.incidentId}
            incidentHidden={detail.incidentHidden === true}
          />
        )}
        {spec.fields.includes('due') && (
          <FormTextField
            formId={formId}
            control={control}
            name="due"
            type="date"
            label="Due by"
            isRequired
            description="An agency date. Overdue from the day after."
          />
        )}
        {spec.fields.includes('status') && (
          <CodeField
            formId={formId}
            control={control}
            name="status"
            label="New status"
            isRequired
            options={workingStatuses
              .filter((w) => w !== detail.summary.status)
              .map((w) => ({ code: w, label: statusLabel(w) }))}
          />
        )}
        {spec.fields.includes('code') && (
          <CodeField
            formId={formId}
            control={control}
            name="code"
            label={spec.codeLabel ?? 'Reason'}
            isRequired
            options={codes}
          />
        )}
        {spec.fields.includes('clearance') && (code === clearedExceptionally || code === prosecutionDeclined) && (
          <p className={styles.stepNote}>
            A prosecutor's decline for a reason other than lack of probable cause is reported by closing as “Cleared by
            exceptional means” with reason B. “Prosecution declined” closes the case without clearing the incident.
          </p>
        )}
        {spec.fields.includes('clearance') && code === clearedExceptionally && (
          <ClearanceFields formId={formId} control={control} today={detail.today} />
        )}
        {spec.fields.includes('victim') && (
          <CodeField
            formId={formId}
            control={control}
            name="victim"
            label="Victim told"
            options={victimNotificationMethods.map((m) => ({ code: m.code, label: `By ${m.label.toLowerCase()}` }))}
            empty="Not yet"
          />
        )}
        {spec.fields.includes('text') && (
          <FormTextField
            formId={formId}
            control={control}
            name="text"
            label={spec.textLabel ?? 'Note'}
            isRequired={Boolean(spec.required.text)}
            multiline
            rows={3}
            maxLength={spec.textMax ?? reasonMaxLength}
          />
        )}
        {problem !== undefined && <ProblemMessage error={problem} action={`Could not ${submitLabel.toLowerCase()}`} />}
        <div className={styles.stepButtons}>
          <Button id={`${formId}-submit`} type="submit" variant="primary" isPending={sending}>
            {submitLabel}
          </Button>
          <Button onPress={onCancel} isDisabled={sending}>
            Cancel
          </Button>
        </div>
      </Form>
      {blocker.status === 'blocked' && (
        <ConfirmDialog
          isOpen
          title="Leave without taking the step?"
          confirmLabel="Leave"
          cancelLabel="Stay"
          onConfirm={() => blocker.proceed()}
          onCancel={() => blocker.reset()}
        >
          What you typed in “{spec.label}” has not been sent.
        </ConfirmDialog>
      )}
    </section>
  );
}

/** After a step: the queues and counts change with it, and so do the filings (a case's status) and task lists. */
export async function afterCaseChange(
  queryClient: ReturnType<typeof useQueryClient>,
  caseId: string,
  rereadCase: boolean,
) {
  const keys: readonly (readonly unknown[])[] = [
    caseKeys.counts,
    caseKeys.queues,
    caseKeys.myTasks,
    caseKeys.caseload,
    // The filings are read under the case's key: rereading the case rereads them, once.
    ...(rereadCase ? [] : [caseKeys.filings(caseId)]),
    // The case read by its incident's number (the incident screen's case card, the by-incident route).
    ['cases', 'by-incident'],
    ...(rereadCase ? [caseKeys.detail(caseId)] : []),
  ];
  await Promise.all(keys.map((queryKey) => queryClient.invalidateQueries({ queryKey })));
}

/** The reasons a Suspend, Close or Don't assign form offers. */
function codeOptions(step: CaseStep, detail: CaseDetail, offersClearance: boolean): CodeLabel[] {
  if (step === 'suspend') return [...suspensionReasons];
  if (step === 'close') return closeChoices(detail.incidentHasLinkedArrest, offersClearance);
  if (step === 'screenOut') return [...screeningDeclineReasons];
  return [];
}

/** What the classic forms warn about before the step is taken: the server refuses some of them (open tasks, filings). */
function StepWarnings({ step, detail }: { step: CaseStep; detail: CaseDetail }) {
  const s = detail.summary;
  const warnings: ReactNode[] = [];
  const ends = step === 'suspend' || step === 'close' || step === 'approve';
  if (ends && s.openTaskCount > 0)
    warnings.push(
      `${s.openTaskCount} open ${s.openTaskCount === 1 ? 'task' : 'tasks'}: complete or cancel ${s.openTaskCount === 1 ? 'it' : 'them'} first, or the server refuses.`,
    );
  const openFilings = (s.filingDraftCount ?? 0) + (s.filingsAwaitingDecision ?? 0);
  if (ends && openFilings > 0)
    warnings.push(
      `${openFilings} ${openFilings === 1 ? 'filing is' : 'filings are'} a draft or waiting for the prosecutor's decision: discard the draft or record the decision first.`,
    );
  if (step === 'screenOut') {
    if (s.isFelony) warnings.push('A felony is charged on this incident. Make sure not assigning it is right.');
    const present = detail.solvability?.current?.factors ?? [];
    if (present.length > 0)
      warnings.push(
        `Solvability factors still present: ${present.map((f) => factorLabel(f).toLowerCase()).join(', ')}.`,
      );
    if (s.openTaskCount > 0)
      warnings.push(`${s.openTaskCount} open ${s.openTaskCount === 1 ? 'task' : 'tasks'} on the case.`);
  }
  if (warnings.length === 0) return null;
  return (
    <StatusMessage kind="warning" title="Before you go on">
      <ul className={styles.warnings}>
        {warnings.map((w, i) => (
          <li key={i}>{w}</li>
        ))}
      </ul>
    </StatusMessage>
  );
}

/**
 * The exceptional clearance a Close carries (NIBRS DE 4 and DE 5, as the incident's NIBRS section asks it): the reason,
 * the date, and the four conditions the FBI requires, confirmed. The reasons and the conditions are the server's
 * (GET /nibrs/code-lists, read once a session), so the screen holds no NIBRS code of its own. The commands check it.
 */
function ClearanceFields({ formId, control, today }: { formId: string; control: Control<StepValues>; today: string }) {
  const lists = useQuery(nibrsCodeListsQuery());
  const { field: confirmed, fieldState: confirmedState } = useController({ name: 'conditionsMet', control });
  // The fields are drawn while the lists load, so the error summary always has a field to point at.
  const conditions = lists.data?.rules.exceptionalClearanceConditions;
  return (
    <>
      {lists.error && <ProblemMessage error={lists.error} action="Could not load the exceptional clearance reasons" />}
      <CodeField
        formId={formId}
        control={control}
        name="clearance"
        label="Reason (DE 4)"
        isRequired
        options={(lists.data?.clearedExceptionally.codes ?? []).map((c) => ({
          code: c.code,
          label: `${c.code} = ${c.meaning}`,
        }))}
        description={lists.data || lists.error ? undefined : 'Loading the reasons…'}
      />
      <FormTextField
        formId={formId}
        control={control}
        name="clearedOn"
        type="date"
        label="Cleared on (DE 5)"
        isRequired
        description={`The agency's date, not after ${formatAgencyDate(today)}.`}
      />
      <fieldset className={styles.clearanceConditions}>
        <legend>The four conditions</legend>
        {conditions ? (
          <ul>
            {conditions.map((c) => (
              <li key={c}>{c}</li>
            ))}
          </ul>
        ) : (
          !lists.error && (
            <p className={styles.muted} aria-busy="true">
              Loading the four conditions…
            </p>
          )
        )}
        <CheckboxField
          id={fieldId(formId, 'conditionsMet')}
          label="All four conditions are met"
          isRequired
          isSelected={confirmed.value}
          onChange={confirmed.onChange}
          onBlur={confirmed.onBlur}
          error={confirmedState.error?.message}
        />
      </fieldset>
    </>
  );
}

/** The form's text fields: every one but the confirmation box. */
type TextKey = Exclude<keyof StepValues, 'conditionsMet'>;

interface BoundSelectProps {
  formId: string;
  control: Control<StepValues>;
  isRequired?: boolean;
}

function BoundSelect({
  formId,
  control,
  name,
  label,
  isRequired,
  options,
  description,
}: BoundSelectProps & {
  name: TextKey;
  label: string;
  options: { id: string; label: string }[];
  description?: string;
}) {
  const { field, fieldState } = useController({ name, control });
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      isRequired={isRequired}
      description={description}
      options={options}
      selectedKey={field.value}
      onSelectionChange={(key) => field.onChange(key)}
      error={fieldState.error?.message}
    />
  );
}

function CodeField({
  options,
  empty,
  ...props
}: BoundSelectProps & {
  name: TextKey;
  label: string;
  options: CodeLabel[];
  empty?: string;
  description?: string;
}) {
  const list = options.map((o) => ({ id: o.code, label: o.label }));
  return <BoundSelect {...props} options={empty ? [{ id: '', label: empty }, ...list] : list} />;
}

/**
 * The users who can hold cases, each with their open cases for a supervisor (the caseload), as the classic form.
 * `leaveOut` is the user, when they see the case only through its unit: the server refuses them naming themselves.
 */
function InvestigatorField({
  user,
  label,
  leaveOut,
  ...props
}: BoundSelectProps & { user: CurrentUser; label?: string | undefined; leaveOut?: string | undefined }) {
  const assignees = useQuery(assigneesQuery);
  const caseload = useQuery({ ...caseloadQuery, enabled: hasPermission(user, Permissions.caseSupervise) });
  const open = new Map((caseload.data ?? []).map((r) => [r.investigatorUserId, r.total]));
  const options = (assignees.data ?? [])
    .filter((a) => a.userId !== leaveOut)
    .map((a) => ({
      id: a.userId,
      label: `${a.displayName} (${a.role === 'You' ? 'you' : a.role}${caseload.data ? `, ${open.get(a.userId) ?? 0} open` : ''})`,
    }));
  if (assignees.error) return <ProblemMessage error={assignees.error} action="Could not load who can hold cases" />;
  return (
    <BoundSelect
      {...props}
      name="investigator"
      label={label ?? (props.isRequired ? 'Investigator' : 'Investigator (optional)')}
      options={props.isRequired ? options : [{ id: '', label: 'Leave unassigned' }, ...options]}
    />
  );
}

/** The agency's units (config.read); without it the case keeps its unit and the field is not shown. */
function UnitField({ user, ...props }: BoundSelectProps & { user: CurrentUser }) {
  const readsUnits = hasPermission(user, Permissions.configRead);
  const units = useQuery({ ...unitsQuery, enabled: readsUnits });
  if (!readsUnits) return null;
  if (units.error) return <ProblemMessage error={units.error} action="Could not load the units" />;
  return (
    <BoundSelect
      {...props}
      name="unit"
      label="Unit (optional)"
      options={[
        { id: '', label: 'No unit' },
        ...(units.data ?? []).map((u) => ({ id: u.id, label: `${'— '.repeat(u.depth)}${u.name}` })),
      ]}
    />
  );
}

/** The agency's activity types (the CaseActivityType picklist), by their value, as the commands take them. */
function TypeField({ label, ...props }: BoundSelectProps & { label: string }) {
  const types = useQuery(picklistQuery('CaseActivityType'));
  if (types.error) return <ProblemMessage error={types.error} action="Could not load the activity types" />;
  return (
    <BoundSelect
      {...props}
      name="type"
      label={label}
      isRequired
      options={(types.data ?? []).map((t) => ({ id: t.value, label: t.label }))}
    />
  );
}

/** A narrative on the incident that records the work (records.read, as the classic choice needs); optional. */
function NarrativeField({
  user,
  incidentId,
  incidentHidden,
  ...props
}: BoundSelectProps & { user: CurrentUser; incidentId: string; incidentHidden: boolean }) {
  // Not for a reader who sees the case only through the unit it is assigned to: the supplements are the incident's.
  const reads =
    !incidentHidden && hasPermission(user, Permissions.recordsRead) && hasPermission(user, Permissions.incidentRead);
  const narratives = useQuery({ ...incidentNarrativesQuery(incidentId), enabled: reads });
  if (!reads) return null;
  if (narratives.error) return <ProblemMessage error={narratives.error} action="Could not load the supplements" />;
  return (
    <BoundSelect
      {...props}
      name="narrative"
      label="Supplement (optional)"
      options={[
        { id: '', label: 'None' },
        ...(narratives.data ?? []).map((n) => ({ id: n.id, label: `${n.title} (#${n.recordNumber})` })),
      ]}
    />
  );
}
