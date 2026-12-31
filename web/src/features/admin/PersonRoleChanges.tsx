// Changing somebody's roles in the agency (roadmap 1.3R, PR 7, R11): giving one from a day to a day, setting a nearer last day, stopping
// one at once, and calling one off. Only the moves the server takes are offered (question 6: from today on, and never longer than it
// was given for; a longer time is given again). Each says beforehand what signs the person out: a role that starts or stops today by
// somebody's hand does, one that starts or ends by its date does not. Roles held for good are changed on the Users screen.
import { useId, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Ban, CalendarX, Plus, Undo2 } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import {
  assignRole,
  cancelRoleAssignment,
  endRoleAssignment,
  refreshPerson,
  revokeRoleAssignment,
  rolesToGiveQuery,
  type PersonRoles as Roles,
  type RoleAssignment,
} from './api';
import { notConfirmed, useConfirmedChange } from './ConfirmRestrictedAccessDialog';
import { dayAfter, formatDate, isCalendarDate } from './dates';
import { PersonRoles } from './PersonRoles';
import {
  canCancelRole,
  canRevoke,
  canSetLastDay,
  checkGiveRole,
  checkLastDay,
  daysInWords,
  giveRoleRefusal,
  lastDayRefusal,
  nearestLastDay,
  toAssignRole,
  type GiveRoleValues,
} from './roleAssignment';
import type { FieldErrors } from './structureForms';
import styles from './admin.module.css';
import personStyles from './person.module.css';

type Pending =
  | { kind: 'give' }
  | { kind: 'last-day'; assignment: RoleAssignment }
  | { kind: 'revoke'; assignment: RoleAssignment }
  | { kind: 'cancel'; assignment: RoleAssignment };

/** What happens to the open sessions of somebody whose roles change today: nothing to say of an account nobody can sign in with. */
const signedOut = (roles: Roles) =>
  roles.isActive ? `${roles.displayName} is signed out and signs in again.` : 'Their account is inactive.';

/** Whether they hold the role for good too, given on the Users screen: what is done here leaves that one. */
const heldForGood = (roles: Roles, role: string) => roles.standingRoles.some((r) => r.role === role);

export function ChangeableRoles({
  roles,
  settings,
  heading,
  headingId,
}: {
  roles: Roles;
  settings: AgencySettings | undefined;
  heading: ReactNode;
  /** The section's heading: the focus goes there when a change takes away the button that opened its dialog. */
  headingId: string;
}) {
  const queryClient = useQueryClient();
  const [pending, setPending] = useState<Pending>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  // The assignment being stopped or called off: its button shows it, and no second change starts meanwhile.
  const [busy, setBusy] = useState<{ id: string; kind: Pending['kind'] }>();
  const { today, displayName: name } = roles;

  const refresh = () => refreshPerson(queryClient, roles.userId);
  const ask = (next: Pending) => {
    if (busy) return;
    setNotice(undefined);
    setProblem(undefined);
    setPending(next);
  };
  const changed = async (message: string) => {
    setPending(undefined);
    await refresh();
    setNotice(message);
  };
  const focusSection = () => focusAfterDialog(() => document.getElementById(headingId));

  /** Stops or calls off a role, once its question is answered: the notice when done, the server's refusal as it comes when not. */
  const take = async (kind: 'revoke' | 'cancel', a: RoleAssignment) => {
    if (busy) return;
    setBusy({ id: a.id, kind });
    setPending(undefined);
    try {
      if (kind === 'revoke') await revokeRoleAssignment(a.id, a.version);
      else await cancelRoleAssignment(a.id, a.version);
      await changed(
        kind === 'revoke'
          ? heldForGood(roles, a.role)
            ? `${a.displayName} ${daysInWords(a)} is revoked. ${name} still holds it for good.`
            : `${a.displayName} is revoked: ${name} no longer has it here.`
          : `${a.displayName} ${daysInWords(a)} is cancelled.`,
      );
    } catch (error) {
      setProblem({ error, action: `Could not ${kind} ${a.displayName}` });
      // What was refused may have changed meanwhile: the next try starts from what it is now.
      void refresh();
    } finally {
      setBusy(undefined);
      focusSection();
    }
  };

  const actions = (a: RoleAssignment) => {
    const which = `${a.displayName} ${daysInWords(a)}`;
    const running = (kind: Pending['kind']) => busy?.id === a.id && busy.kind === kind;
    return (
      <>
        {canSetLastDay(a, today) && (
          <Button onPress={() => ask({ kind: 'last-day', assignment: a })}>
            <CalendarX aria-hidden="true" />
            {a.endsOn ? 'End sooner' : 'Set last day'} <span className="sr-only">of {which}</span>
          </Button>
        )}
        {canRevoke(a) && (
          <Button isPending={running('revoke')} onPress={() => ask({ kind: 'revoke', assignment: a })}>
            <Ban aria-hidden="true" />
            Revoke now <span className="sr-only">{which}</span>
          </Button>
        )}
        {canCancelRole(a, today) && (
          <Button isPending={running('cancel')} onPress={() => ask({ kind: 'cancel', assignment: a })}>
            <Undo2 aria-hidden="true" />
            Cancel <span className="sr-only">{which}</span>
          </Button>
        )}
      </>
    );
  };

  const asked = pending?.kind === 'revoke' || pending?.kind === 'cancel' ? pending : undefined;
  return (
    <>
      <div className={personStyles.sectionHead}>
        {heading}
        <Button onPress={() => ask({ kind: 'give' })}>
          <Plus aria-hidden="true" />
          Give a role
        </Button>
      </div>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem && <Refusal error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />}
      <PersonRoles roles={roles} settings={settings} actions={actions} />
      {pending?.kind === 'give' && (
        <GiveRoleDialog
          roles={roles}
          onCancel={() => setPending(undefined)}
          onRefused={() => void refresh()}
          onSaved={changed}
        />
      )}
      {pending?.kind === 'last-day' && (
        <LastDayDialog
          roles={roles}
          // As read last: after a refusal because somebody else changed it, the dialog shows it as it is now and sends that version.
          assignment={roles.assignments.find((a) => a.id === pending.assignment.id) ?? pending.assignment}
          onCancel={() => setPending(undefined)}
          onRefused={() => void refresh()}
          onSaved={async (message) => {
            await changed(message);
            focusSection();
          }}
        />
      )}
      <ConfirmDialog
        isOpen={asked !== undefined}
        title={
          !asked
            ? ''
            : asked.kind === 'revoke'
              ? `Revoke ${asked.assignment.displayName} now?`
              : `Cancel ${asked.assignment.displayName}?`
        }
        confirmLabel={asked?.kind === 'cancel' ? 'Cancel the role' : 'Revoke the role'}
        cancelLabel="Keep it"
        announceBody
        onCancel={() => setPending(undefined)}
        onConfirm={() => asked && void take(asked.kind, asked.assignment)}
      >
        {asked && <Consequence kind={asked.kind} assignment={asked.assignment} roles={roles} />}
      </ConfirmDialog>
    </>
  );
}

/** What revoking or cancelling does, and which of the two fits on the first day, when both can be done. */
function Consequence({
  kind,
  assignment: a,
  roles,
}: {
  kind: 'revoke' | 'cancel';
  assignment: RoleAssignment;
  roles: Roles;
}) {
  const firstDay = a.startsOn === roles.today;
  return (
    <>
      {kind === 'revoke' ? (
        <p>
          The role stops at once. {signedOut(roles)}
          {firstDay
            ? ' The history says they held it today. If it was given by mistake, cancel it instead.'
            : canSetLastDay(a, roles.today) && ' To let them finish the day, set today as its last day instead.'}
        </p>
      ) : firstDay ? (
        <p>
          The role stops at once. {signedOut(roles)} The history says it was called off. If they worked with it today,
          revoke it instead.
        </p>
      ) : (
        <p>
          It would start on {formatDate(a.startsOn)}. Cancelled before then, it never counts, and nobody is signed out.
          It stays in the history as cancelled.
        </p>
      )}
      <HeldForGood roles={roles} role={a.role} />
    </>
  );
}

function HeldForGood({ roles, role }: { roles: Roles; role: string }) {
  return heldForGood(roles, role) ? (
    <p>They also hold this role for good. That stays until it is taken away on Users.</p>
  ) : null;
}

/** A refusal in the server's words; the last administrator's also says the first day without one, in words. */
function Refusal({ error, action, onDismiss }: { error: unknown; action: string; onDismiss?: () => void }) {
  const date = isProblem(error, ProblemCodes.lastAdministrator) ? error.problem.date : undefined;
  if (!date) return <ProblemMessage error={error} action={action} {...(onDismiss ? { onDismiss } : {})} />;
  return (
    <StatusMessage
      kind="error"
      title={`The agency would have no administrator on ${formatDate(date)}`}
      dismissible={onDismiss !== undefined}
      onDismiss={onDismiss}
    >
      Nothing was changed. First make somebody else an administrator for every day there would be none: an active user
      who can manage both users and roles. A jurisdiction administrator does not count.
    </StatusMessage>
  );
}

function GiveRoleDialog({
  roles,
  onCancel,
  onSaved,
  onRefused,
}: {
  roles: Roles;
  onCancel: () => void;
  onSaved: (notice: string) => Promise<void>;
  /** A refusal other than a field's: the person's roles are read again, so the next try starts from what they are now. */
  onRefused: () => void;
}) {
  const { today, displayName: name } = roles;
  const options = useQuery(rolesToGiveQuery);
  const [values, setValues] = useState<GiveRoleValues>({ role: '', startsOn: today, endsOn: '' });
  const formRef = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(formRef);
  const [errors, setErrors] = useState<FieldErrors<keyof GiveRoleValues>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const confirmed = useConfirmedChange(
    `This role opens restricted access, or a part of the system that is limited to some units. As far as their units allow, ${name} will be able to:`,
  );
  const refused = giveRoleRefusal(problem);
  const fieldError = (field: keyof GiveRoleValues) => errors[field] ?? refused?.fields[field];
  // What was wrong is put right as it is typed: the message goes with the value it was about.
  const set = (field: keyof GiveRoleValues) => (value: string) => {
    setValues((v) => ({ ...v, [field]: value }));
    setErrors({});
    setProblem(undefined);
  };
  const roleName = (key: string) => options.data?.find((r) => r.name === key)?.displayName ?? 'The role';

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkGiveRole(values, today, roles.assignments);
    setErrors(found);
    setProblem(undefined);
    if (Object.keys(found).length > 0) {
      focusFirstInvalid();
      return;
    }
    setBusy(true);
    try {
      const saved = await confirmed.run((confirmRestrictedAccess) =>
        assignRole(roles.userId, { ...toAssignRole(values), confirmRestrictedAccess }),
      );
      if (saved === notConfirmed) return;
      await onSaved(
        `${name} has ${roleName(values.role)} ${daysInWords({ startsOn: values.startsOn, endsOn: values.endsOn || null })}.`,
      );
    } catch (error) {
      setProblem(error);
      onRefused();
      if (giveRoleRefusal(error)) focusFirstInvalid();
    } finally {
      setBusy(false);
    }
  };

  return (
    <FormDialog isOpen title={`Give ${name} a role`} onCancel={onCancel}>
      <form ref={formRef} onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {options.error ? (
          <ProblemMessage error={options.error} action="Could not load the roles" />
        ) : !options.data ? (
          <p role="status">Loading the roles…</p>
        ) : (
          <SelectField
            label="Role"
            isRequired
            placeholder="Choose a role"
            help="It counts in this agency alone. A role for every agency of theirs is given on the Users screen."
            {...(heldForGood(roles, values.role)
              ? {
                  description:
                    'They hold this role for good already. Given here too, it stays for these days if that one is taken away.',
                }
              : {})}
            options={options.data.map((r) => ({ id: r.name, label: r.displayName }))}
            selectedKey={values.role || undefined}
            onSelectionChange={set('role')}
            error={fieldError('role')}
          />
        )}
        <div className={personStyles.days}>
          <TextField
            label="First day"
            type="date"
            isRequired
            value={values.startsOn}
            onChange={set('startsOn')}
            error={fieldError('startsOn')}
          />
          <TextField
            label="Last day"
            type="date"
            value={values.endsOn}
            onChange={set('endsOn')}
            error={fieldError('endsOn')}
          />
        </div>
        <p className={styles.note} aria-live="polite">
          {startOf(values, roles)}
        </p>
        <OtherRefusals problem={problem} refused={refused} action="Could not give the role" />
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy} isDisabled={!options.data}>
            Give the role
          </Button>
        </div>
      </form>
      {confirmed.dialog}
    </FormDialog>
  );
}

/** When a role given for these days starts and stops, and whether it signs the person out; nothing while the first day is no day. */
function startOf({ startsOn, endsOn }: GiveRoleValues, roles: Roles): string {
  if (!isCalendarDate(startsOn) || startsOn < roles.today) return '';
  const start =
    startsOn === roles.today
      ? `It counts at once. ${signedOut(roles)}`
      : `It starts by itself on ${formatDate(startsOn)}, and signs nobody out.`;
  if (!endsOn) return `${start} With no last day, it stays until you set one or revoke it.`;
  return isCalendarDate(endsOn) && endsOn >= startsOn
    ? `${start} It stops by itself after ${formatDate(endsOn)}.`
    : start;
}

function LastDayDialog({
  roles,
  assignment: a,
  onCancel,
  onSaved,
  onRefused,
}: {
  roles: Roles;
  assignment: RoleAssignment;
  onCancel: () => void;
  onSaved: (notice: string) => Promise<void>;
  onRefused: () => void;
}) {
  const { today, displayName: name } = roles;
  const noteId = useId();
  // The nearest day it can be, which is what somebody who ends a role sooner most often means.
  const [endsOn, setEndsOn] = useState(() => nearestLastDay(a, today));
  const formRef = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(formRef);
  const [found, setFound] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const refused = lastDayRefusal(problem);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const wrong = checkLastDay(endsOn, a, today);
    setFound(wrong);
    setProblem(undefined);
    if (wrong) {
      focusFirstInvalid();
      return;
    }
    setBusy(true);
    try {
      await endRoleAssignment(a.id, endsOn, a.version);
      await onSaved(`${a.displayName} ends on ${formatDate(endsOn)}, its last day.`);
    } catch (error) {
      setProblem(error);
      onRefused();
      if (lastDayRefusal(error)) focusFirstInvalid();
    } finally {
      setBusy(false);
    }
  };

  return (
    <FormDialog isOpen title={`Last day of ${a.displayName}`} onCancel={onCancel} describedBy={noteId}>
      <form ref={formRef} onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p id={noteId} className={styles.note}>
          {name} has it {daysInWords(a)}. It stops at midnight after its last day, and signs nobody out.
          {a.endsOn && ` For longer, give the role again from ${formatDate(dayAfter(a.endsOn))}.`}
        </p>
        <TextField
          label="Last day"
          type="date"
          isRequired
          // The dialog opens to ask for the day (the dialog pattern), so the field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          value={endsOn}
          onChange={(value) => {
            setEndsOn(value);
            setFound(undefined);
            setProblem(undefined);
          }}
          error={found ?? refused?.fields.endsOn}
        />
        <OtherRefusals problem={problem} refused={refused} action="Could not set the last day" />
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            Set the last day
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

/** What a refusal says that is about no field of the form. */
function OtherRefusals({
  problem,
  refused,
  action,
}: {
  problem: unknown;
  refused: { other: string[] } | undefined;
  action: string;
}) {
  if (problem === undefined) return null;
  if (!refused) return <Refusal error={problem} action={action} />;
  if (refused.other.length === 0) return null;
  return (
    <StatusMessage kind="error" title={action}>
      {refused.other.map((m) => (
        <p key={m}>{m}</p>
      ))}
    </StatusMessage>
  );
}
