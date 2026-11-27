// The case's steps (Documents/specs/web-cases.md, "Steps"): a toolbar of what the user may do now (caseActions.ts),
// opening one form at a time in place, as the classic page does. Cases have no edit lock: each step is a command the
// server checks again (the investigator-or-supervisor rules, the agency's approval and screening settings), and its
// refusal is shown in its words, the form and its values kept. A step answers the case read back, which replaces the
// one on screen.
import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useBlocker } from '@tanstack/react-router';
import { zodResolver } from '@hookform/resolvers/zod';
import { useController, useForm, type Control } from 'react-hook-form';
import { z } from 'zod';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField } from '../../components/fields';
import { applyServerErrors, ErrorSummary, fieldId, Form, FormTextField, serverFieldKey } from '../../components/form';
import { claimFocus } from '../../layout/focusHeading';
import { assigneesQuery, caseKeys, caseloadQuery, caseQuery, caseStepRoutes, unitsQuery, type CaseDetail } from './api';
import { caseRoles, caseSteps, type CaseStep } from './caseActions';
import {
  closeChoices,
  factorLabel,
  screeningDeclineReasons,
  statusLabel,
  suspensionReasons,
  victimNotificationMethods,
  workingStatuses,
  type CodeLabel,
} from './caseCodes';
import styles from './caseScreen.module.css';

/** Case.MaxReasonLength: every note, reason and explanation a step takes (the commands' validators). */
export const reasonMaxLength = 1000;

/** What every step's form holds; each step uses the fields it needs. */
export interface StepValues {
  investigator: string;
  unit: string;
  status: string;
  code: string;
  victim: string;
  text: string;
}

interface StepSpec {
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
  codeLabel?: string;
}

/** The labels and rules of each step (CaseDetails.razor: ActionLabel, ActionHelp and the forms), for the user's role. */
export function stepSpec(step: CaseStep, detail: CaseDetail, mustAsk: boolean): StepSpec | undefined {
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
    case 'close':
      return {
        label: mustAsk ? 'Ask to close' : 'Close case',
        help: mustAsk
          ? 'A supervisor approves the closure. The case stays on your list until they decide.'
          : 'The work on the case has ended. A closed case can be reopened by a supervisor.',
        submit: mustAsk ? 'Send for approval' : 'Close case',
        fields: ['code', 'text'],
        required: { code: 'Choose the disposition.', text: 'Describe the outcome before closing the case.' },
        codeLabel: 'Disposition',
        textLabel: 'Explanation',
      };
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

/** The Zod schema of a step's form: what the validators refuse empty, and the lengths (Case.MaxReasonLength). */
export function stepSchema(spec: StepSpec) {
  const field = (name: keyof StepValues) => {
    const message = spec.required[name];
    const base = z.string().max(reasonMaxLength, `At most ${reasonMaxLength} characters.`);
    return message ? base.refine((v) => v.trim().length > 0, message) : base;
  };
  return z.object({
    investigator: field('investigator'),
    unit: field('unit'),
    status: field('status'),
    code: field('code'),
    victim: field('victim'),
    text: field('text'),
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
};

/** The values a step's form opens with (CaseDetails.razor, StartAction). */
export function initialValues(step: CaseStep, detail: CaseDetail, userId: string): StepValues {
  const s = detail.summary;
  const values: StepValues = {
    investigator: '',
    unit: s.assignedUnitId ?? '',
    status: '',
    code: '',
    victim: '',
    text: '',
  };
  // Asking again after a return starts from what was asked before.
  const returned = detail.approval?.returned;
  if (
    returned &&
    ((step === 'suspend' && returned.kind === 'Suspend') || (step === 'close' && returned.kind === 'Close'))
  )
    return { ...values, code: returned.disposition, text: returned.reason };
  if (step === 'changeStatus') values.status = workingStatuses.find((w) => w !== s.status) ?? '';
  void userId;
  return values;
}

/** The request each step sends, typed by its route. */
export async function sendStep(step: CaseStep, caseId: string, v: StepValues, mustAsk: boolean) {
  const blank = (x: string) => (x.trim() ? x.trim() : null);
  switch (step) {
    case 'approve':
      return caseStepRoutes.approve(caseId, { note: blank(v.text) });
    case 'returnRequest':
      return caseStepRoutes.returnRequest(caseId, { note: v.text.trim() });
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
      return (mustAsk ? caseStepRoutes.requestClosure : caseStepRoutes.close)(caseId, {
        disposition: v.code,
        reason: v.text.trim(),
      });
    case 'reopen':
      return caseStepRoutes.reopen(caseId, { reason: v.text.trim() });
    default:
      throw new Error(`Not a case step: ${step}`);
  }
}

/** What the page says once a step is taken (CaseDetails.razor, SubmitActionAsync). */
export function doneMessage(step: CaseStep, detail: CaseDetail, v: StepValues, mustAsk: boolean): string {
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
    default:
      return 'Done.';
  }
}

/** Steps this slice builds; the work log's (log activity, assign task) come with its own slice. */
const builtSteps: ReadonlySet<CaseStep> = new Set<CaseStep>([
  'approve',
  'returnRequest',
  'withdraw',
  'screenIn',
  'screenOut',
  'assign',
  'changeStatus',
  'unassign',
  'suspend',
  'close',
  'reopen',
]);

export function CaseSteps({ detail, user }: { detail: CaseDetail; user: CurrentUser }) {
  const roles = caseRoles(user, detail);
  const steps = caseSteps(user, detail).filter((s) => builtSteps.has(s));
  const [open, setOpen] = useState<CaseStep>();
  const [done, setDone] = useState<string>();
  const buttons = useRef(new Map<CaseStep, HTMLButtonElement | null>());
  const doneRef = useRef<HTMLDivElement>(null);
  const toolbarId = useId();

  const openSpec = open ? stepSpec(open, detail, roles.mustAsk) : undefined;
  if (steps.length === 0 && !done) return null;
  const close = (focus?: CaseStep) => {
    setOpen(undefined);
    if (focus) buttons.current.get(focus)?.focus();
  };
  return (
    <section className={styles.steps} aria-label="Case steps">
      {done && (
        <div ref={doneRef} tabIndex={-1} className={styles.stepDone}>
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done}
          </StatusMessage>
        </div>
      )}
      {steps.length > 0 && (
        <div role="toolbar" aria-label="Case actions" id={toolbarId} className={styles.toolbar}>
          {steps.map((s) => {
            const spec = stepSpec(s, detail, roles.mustAsk);
            if (!spec) return null;
            return (
              <Button
                key={s}
                ref={(el: HTMLButtonElement | null) => {
                  buttons.current.set(s, el);
                }}
                variant={open === s ? 'primary' : 'secondary'}
                aria-expanded={open === s}
                aria-controls={open === s ? `case-step-${s}` : undefined}
                onPress={() => {
                  setDone(undefined);
                  setOpen(open === s ? undefined : s);
                }}
              >
                {spec.label}
              </Button>
            );
          })}
        </div>
      )}
      {openSpec && open && (
        <StepForm
          key={`${open}-${detail.summary.id}`}
          step={open}
          spec={openSpec}
          detail={detail}
          user={user}
          mustAsk={roles.mustAsk}
          onCancel={() => close(open)}
          onDone={(message) => {
            setOpen(undefined);
            setDone(message);
            // The message takes the focus once it is on the page: the step's button may be gone with the step.
            requestAnimationFrame(() => claimFocus(doneRef.current));
          }}
        />
      )}
    </section>
  );
}

interface StepFormProps {
  step: CaseStep;
  spec: StepSpec;
  detail: CaseDetail;
  user: CurrentUser;
  mustAsk: boolean;
  onCancel: () => void;
  onDone: (message: string) => void;
}

function StepForm({ step, spec, detail, user, mustAsk, onCancel, onDone }: StepFormProps) {
  const formId = `case-step-${step}`;
  const queryClient = useQueryClient();
  const caseId = detail.summary.id;
  const form = useForm<StepValues>({
    defaultValues: initialValues(step, detail, user.userId),
    resolver: zodResolver(stepSchema(spec)),
    shouldFocusError: false,
  });
  const { control, handleSubmit, formState } = form;
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [changed, setChanged] = useState<string>();
  const [sending, setSending] = useState(false);

  // Leaving with something typed asks first (frontend-conventions, "Unsaved changes").
  const unsaved = formState.isDirty && !sending;
  const blocker = useBlocker({ shouldBlockFn: () => unsaved, enableBeforeUnload: () => unsaved, withResolver: true });

  // The form's first field takes the focus when it opens (claimFocus, so the page heading does not take it back).
  const first = spec.fields[0];
  useEffect(() => {
    claimFocus(document.getElementById(first ? fieldId(formId, first) : `${formId}-submit`));
  }, [first, formId]);

  const submit = handleSubmit(async (values) => {
    setProblem(undefined);
    setUnplaced([]);
    setChanged(undefined);
    setSending(true);
    try {
      // Approve and return name no request (API gap 5): read the case again and send only if the request waiting is
      // still the one on screen.
      if (step === 'approve' || step === 'returnRequest') {
        const shown = detail.approval?.pending?.id;
        const now = await queryClient.fetchQuery({ ...caseQuery(caseId), staleTime: 0 });
        if (now.approval?.pending?.id !== shown) {
          setChanged(
            now.approval?.pending
              ? 'The request changed while you were reading it. Read the new one above before you decide.'
              : 'The request was decided or withdrawn meanwhile. Nothing was sent.',
          );
          setSending(false);
          return;
        }
      }
      const answer = await sendStep(step, caseId, values, mustAsk);
      if (answer) queryClient.setQueryData(caseKeys.detail(caseId), answer);
      await afterCaseChange(queryClient, caseId, !answer);
      onDone(doneMessage(step, detail, values, mustAsk));
    } catch (e) {
      setSending(false);
      const placed = applyServerErrors(e, form, (name) => serverFields[serverFieldKey(name)]);
      if (placed.handled) setUnplaced(placed.unplaced);
      else setProblem(e);
      // Someone changed the case meanwhile: read it again; the form and its values stay.
      if (isProblem(e, ProblemCodes.concurrency))
        void queryClient.invalidateQueries({ queryKey: caseKeys.detail(caseId) });
    }
  });

  const labels: Partial<Record<keyof StepValues, string>> = {
    investigator: 'Investigator',
    unit: 'Unit',
    status: 'New status',
    code: spec.codeLabel,
    victim: 'Victim told',
    text: spec.textLabel,
  };

  return (
    <section id={formId} className={styles.card} aria-labelledby={`${formId}-title`}>
      <h2 id={`${formId}-title`} className={styles.cardTitle}>
        {spec.label}
      </h2>
      <p className={styles.cardLead}>{spec.help}</p>
      <StepWarnings step={step} detail={detail} />
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={labels}
        other={unplaced}
        submitCount={formState.submitCount}
      />
      <Form id={`${formId}-form`} label={spec.label} onSubmit={(e) => void submit(e)} className={styles.stepForm}>
        {spec.fields.includes('investigator') && (
          <InvestigatorField
            formId={formId}
            control={control}
            isRequired={Boolean(spec.required.investigator)}
            user={user}
          />
        )}
        {spec.fields.includes('unit') && <UnitField formId={formId} control={control} user={user} />}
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
            options={codeOptions(step, detail)}
          />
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
            maxLength={reasonMaxLength}
          />
        )}
        {changed && (
          <StatusMessage kind="warning" title="Nothing was sent">
            {changed}
          </StatusMessage>
        )}
        {problem !== undefined && <ProblemMessage error={problem} action={`Could not ${spec.submit.toLowerCase()}`} />}
        <div className={styles.stepButtons}>
          <Button id={`${formId}-submit`} type="submit" variant="primary" isPending={sending}>
            {spec.submit}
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
  const keys = [caseKeys.counts, caseKeys.queues, caseKeys.myTasks, caseKeys.caseload, caseKeys.filings(caseId)];
  if (rereadCase) keys.push(caseKeys.detail(caseId) as unknown as (typeof keys)[number]);
  await Promise.all(keys.map((queryKey) => queryClient.invalidateQueries({ queryKey })));
}

/** The reasons a Suspend, Close or Don't assign form offers. */
function codeOptions(step: CaseStep, detail: CaseDetail): CodeLabel[] {
  if (step === 'suspend') return [...suspensionReasons];
  if (step === 'close') return closeChoices(detail.incidentHasLinkedArrest);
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
  name: keyof StepValues;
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
}: BoundSelectProps & { name: keyof StepValues; label: string; options: CodeLabel[]; empty?: string }) {
  const list = options.map((o) => ({ id: o.code, label: o.label }));
  return <BoundSelect {...props} options={empty ? [{ id: '', label: empty }, ...list] : list} />;
}

/** The users who can hold cases, each with their open cases for a supervisor (the caseload), as the classic form. */
function InvestigatorField({ user, ...props }: BoundSelectProps & { user: CurrentUser }) {
  const assignees = useQuery(assigneesQuery);
  const caseload = useQuery({ ...caseloadQuery, enabled: hasPermission(user, Permissions.caseSupervise) });
  const open = new Map((caseload.data ?? []).map((r) => [r.investigatorUserId, r.total]));
  const options = (assignees.data ?? []).map((a) => ({
    id: a.userId,
    label: `${a.displayName} (${a.role === 'You' ? 'you' : a.role}${caseload.data ? `, ${open.get(a.userId) ?? 0} open` : ''})`,
  }));
  if (assignees.error) return <ProblemMessage error={assignees.error} action="Could not load who can hold cases" />;
  return (
    <BoundSelect
      {...props}
      name="investigator"
      label={props.isRequired ? 'Investigator' : 'Investigator (optional)'}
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
