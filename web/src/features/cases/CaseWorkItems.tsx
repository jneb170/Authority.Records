// The actions on a section's items (Documents/specs/web-cases.md, "Work log"): a task's Done, Change and Cancel, an
// activity entry's Strike, and recording the solvability factors. Each opens its form in place under its item, as the
// removed classic page did, on the rules of caseActions.ts; the server checks each again and its refusal is shown as it words it.
import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import type { CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { CheckboxField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { claimFocus } from '../../layout/focusHeading';
import { caseKeys, caseWorkRoutes, type CaseDetail, type CaseTask } from './api';
import { canAssessSolvability, canDoTask, canManageTask, canStrike } from './caseActions';
import { solvabilityFactors } from './caseCodes';
import {
  activityMaxLength,
  afterCaseChange,
  blankValues,
  initialValues,
  StepForm,
  type StepContext,
  type StepSpec,
  type StepValues,
} from './CaseSteps';
import { performedIso } from './performedAt';
import styles from './caseScreen.module.css';
import { focusWhenPresent } from '../../components/focusAfterDialog';

type Activity = CaseDetail['activities'][number];
type TaskForm = 'complete' | 'change' | 'cancel';

const blank = (x: string) => (x.trim() ? x.trim() : null);

/** The form specs of a task's actions (CaseDetails.razor, the task forms). */
function taskSpec(form: TaskForm, task: CaseTask): StepSpec {
  switch (form) {
    case 'complete':
      return {
        label: `Done: ${task.typeLabel}`,
        help: 'The task is marked done and the work is logged in the activity log.',
        submit: 'Mark done and log it',
        fields: ['when', 'narrative', 'text'],
        required: { text: 'Describe what was done.' },
        textLabel: 'What was done',
        textMax: activityMaxLength,
      };
    case 'change':
      return {
        label: `Change: ${task.typeLabel}`,
        help: 'Give the task to someone else, or a new due date.',
        submit: 'Save changes',
        fields: ['investigator', 'due'],
        required: { investigator: 'Choose who is to do the task.', due: 'Choose the due date.' },
        investigatorLabel: 'For',
      };
    case 'cancel':
      return {
        label: `Cancel task: ${task.typeLabel}`,
        help: 'The task stays on the case, marked cancelled, with your reason.',
        submit: 'Cancel task',
        fields: ['text'],
        required: { text: 'Say why the task is no longer needed.' },
        textLabel: 'Why is the task no longer needed?',
      };
  }
}

/**
 * A message said once an action is done, which takes the focus (its button may be gone with the item's state). A
 * section whose items can leave it (a task done moves out of the open tasks) holds it for them.
 */
export function useDoneMessage() {
  const [done, setDone] = useState<string>();
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (done) claimFocus(ref.current);
  }, [done]);
  const view = done ? (
    <div ref={ref} tabIndex={-1} className={styles.stepDone}>
      <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
        {done}
      </StatusMessage>
    </div>
  ) : null;
  return { view, setDone };
}

export function TaskActions({
  task,
  detail,
  user,
  ctx,
  onDone,
}: {
  task: CaseTask;
  detail: CaseDetail;
  user: CurrentUser;
  ctx: StepContext;
  /** Says what was done, outside the task: a task done or cancelled leaves the open tasks, and this with it. */
  onDone: (message: string | undefined) => void;
}) {
  const [open, setOpen] = useState<TaskForm>();
  const buttons = useRef(new Map<TaskForm, HTMLButtonElement | null>());
  const does = canDoTask(user, detail, task);
  const manages = canManageTask(user, detail, task);
  if (!does && !manages) return null;

  const start = (form: TaskForm) => {
    onDone(undefined);
    setOpen(open === form ? undefined : form);
  };
  const button = (form: TaskForm, label: string) => (
    <Button
      ref={(el: HTMLButtonElement | null) => {
        buttons.current.set(form, el);
      }}
      aria-label={`${label}: ${task.typeLabel}`}
      aria-expanded={open === form}
      onPress={() => start(form)}
    >
      {label}
    </Button>
  );
  const initial: StepValues = {
    ...initialValues('logActivity', detail, user.userId, ctx),
    investigator: task.assigneeUserId,
    due: task.dueOn,
  };
  const send = async (values: StepValues) => {
    if (open === 'complete')
      await caseWorkRoutes.completeTask(task.id, {
        performedAt: performedIso(values.when, values.whenChoice, ctx.zone, ctx.modes) ?? null,
        summary: values.text.trim(),
        narrativeId: blank(values.narrative),
      });
    else if (open === 'change')
      await caseWorkRoutes.changeTask(task.id, { assigneeUserId: values.investigator, dueOn: values.due });
    else await caseWorkRoutes.cancelTask(task.id, { reason: values.text.trim() });
    return undefined;
  };
  return (
    <div className={styles.itemActions}>
      {open === undefined && (
        <div className={styles.toolbar}>
          {does && button('complete', 'Done')}
          {manages && button('change', 'Change')}
          {manages && button('cancel', 'Cancel task')}
        </div>
      )}
      {open && (
        <StepForm
          key={open}
          formId={`case-task-${task.id}-${open}`}
          keepDue={task.dueOn}
          spec={taskSpec(open, task)}
          detail={detail}
          user={user}
          ctx={ctx}
          initial={initial}
          headingLevel={3}
          send={send}
          done={() =>
            open === 'complete'
              ? 'Task done. The work is in the activity log.'
              : open === 'change'
                ? 'Task changed.'
                : 'Task cancelled.'
          }
          onCancel={() => {
            const was = open;
            setOpen(undefined);
            focusWhenPresent(() => buttons.current.get(was));
          }}
          onDone={(message) => {
            setOpen(undefined);
            onDone(message);
          }}
        />
      )}
    </div>
  );
}

export function StrikeAction({
  activity,
  detail,
  user,
  ctx,
}: {
  activity: Activity;
  detail: CaseDetail;
  user: CurrentUser;
  ctx: StepContext;
}) {
  const [open, setOpen] = useState(false);
  const { view, setDone } = useDoneMessage();
  const button = useRef<HTMLButtonElement>(null);
  if (!canStrike(user, detail, activity) && !view) return null;
  const spec: StepSpec = {
    label: `Strike: ${activity.typeLabel}`,
    help: 'The entry stays in the log, struck through, with who struck it, when and why. It is never removed.',
    submit: 'Strike entry',
    fields: ['text'],
    required: { text: 'Say why the entry is being struck.' },
    textLabel: 'Why is this entry being struck?',
  };
  return (
    <div className={styles.itemActions}>
      {!open && canStrike(user, detail, activity) && (
        <Button ref={button} aria-label={`Strike: ${activity.typeLabel}`} onPress={() => setOpen(true)}>
          Strike
        </Button>
      )}
      {open && (
        <StepForm
          formId={`case-strike-${activity.id}`}
          spec={spec}
          detail={detail}
          user={user}
          ctx={ctx}
          initial={blankValues()}
          headingLevel={3}
          send={async (values) => {
            await caseWorkRoutes.strikeActivity(activity.id, { reason: values.text.trim() });
            return undefined;
          }}
          done={() => 'Entry struck.'}
          onCancel={() => {
            setOpen(false);
            focusWhenPresent(() => button.current);
          }}
          onDone={(message) => {
            setOpen(false);
            setDone(message);
          }}
        />
      )}
      {view}
    </div>
  );
}

/**
 * Record or change the solvability factors: the ten factors with their hints (and points where the agency weights
 * them), from the current answer or, never recorded, from what the report suggests; the running score.
 */
export function SolvabilityEditor({ detail, user }: { detail: CaseDetail; user: CurrentUser }) {
  const sol = detail.solvability;
  const queryClient = useQueryClient();
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState<Set<string>>(new Set());
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const { view, setDone } = useDoneMessage();
  const startButton = useRef<HTMLButtonElement>(null);
  const fieldset = useRef<HTMLFieldSetElement>(null);
  useEffect(() => {
    if (editing) claimFocus(fieldset.current?.querySelector('input') ?? null);
  }, [editing]);
  if (!sol || !canAssessSolvability(user, detail)) return view;

  const current = sol.current;
  const reporter = sol.reportedByUserId === user.userId;
  const weight = (code: string) => sol.weights[code] ?? (sol.isWeighted ? 0 : 1);
  const score = [...draft].reduce((n, code) => n + weight(code), 0);
  const start = () => {
    setDone(undefined);
    setProblem(undefined);
    setDraft(new Set(current?.factors ?? sol.suggested ?? []));
    setEditing(true);
  };
  const save = async () => {
    setSending(true);
    setProblem(undefined);
    try {
      const codes = solvabilityFactors.map((f) => f.code).filter((c) => draft.has(c));
      const answer = await caseWorkRoutes.assessSolvability(detail.summary.id, { presentFactors: codes });
      if (answer) queryClient.setQueryData(caseKeys.detail(detail.summary.id), answer);
      await afterCaseChange(queryClient, detail.summary.id, !answer);
      setEditing(false);
      setDone(
        codes.length === 0
          ? 'Solvability recorded: none of the factors.'
          : `Solvability recorded: ${codes.length} ${codes.length === 1 ? 'factor' : 'factors'}.`,
      );
    } catch (e) {
      setProblem(e);
    } finally {
      setSending(false);
    }
  };

  if (!editing)
    return (
      <>
        {!current && (
          <p className={styles.muted}>
            {reporter
              ? 'You wrote the report: tick what it shows so the screener can decide.'
              : 'Record what the report shows so the case can be screened.'}
          </p>
        )}
        <div className={styles.toolbar}>
          <Button ref={startButton} onPress={start}>
            {current ? 'Change factors' : 'Record factors'}
          </Button>
        </div>
        {view}
      </>
    );
  return (
    <div className={styles.solvabilityForm}>
      {!current && sol.suggestionReasons && sol.suggestionReasons.length > 0 && (
        <p className={styles.muted}>Pre-filled from the report. {sol.suggestionReasons.join(' ')}</p>
      )}
      <fieldset ref={fieldset} className={styles.factorFieldset}>
        <legend>Solvability factors present in the report</legend>
        {solvabilityFactors.map((f) => (
          <CheckboxField
            key={f.code}
            isSelected={draft.has(f.code)}
            onChange={(on: boolean) =>
              setDraft((d) => {
                const next = new Set(d);
                if (on) next.add(f.code);
                else next.delete(f.code);
                return next;
              })
            }
            label={
              <span className={styles.stack}>
                <span className={styles.strong}>
                  {f.label}
                  {sol.isWeighted ? ` (${weight(f.code)} pt)` : ''}
                </span>
                <span className={styles.muted}>{f.hint}</span>
              </span>
            }
          />
        ))}
      </fieldset>
      <p className={styles.muted} aria-live="polite">
        Anything not ticked is recorded as "no". Score: {score} of {sol.maxScore}.
      </p>
      {problem !== undefined && <ProblemMessage error={problem} action="Could not record the factors" />}
      <div className={styles.toolbar}>
        <Button variant="primary" onPress={() => void save()} isPending={sending}>
          Save factors
        </Button>
        <Button
          isDisabled={sending}
          onPress={() => {
            setEditing(false);
            focusWhenPresent(() => startButton.current);
          }}
        >
          Cancel
        </Button>
      </div>
    </div>
  );
}
