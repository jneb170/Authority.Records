// The agency's shifts (roadmap 1.3R, PR 2): each with its times on the 24-hour clock in the agency's time zone, one that
// ends before it starts crossing midnight; add, change, deactivate (refused while people are assigned to it) and reactivate.
// For holders of admin.org; the route already answers "Page not found" to anyone else. A change sends the version the
// list returned (`expectedVersion`). The server is the authority on every rule and words every refusal.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Moon, Pencil, Plus, Power, PowerOff } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { FormDialog } from '../../components/FormDialog';
import { TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  adminKeys,
  createShift,
  deactivateShift,
  reactivateShift,
  shiftsQuery,
  updateShift,
  type Shift,
} from './api';
import {
  checkShift,
  crossesMidnight,
  hhmm,
  limits,
  serverErrors,
  shiftValues,
  toCreateShift,
  toUpdateShift,
  type FieldErrors,
  type ShiftValues,
} from './structureForms';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import styles from './admin.module.css';

/** "07:00 to 15:00", or "22:00 to 06:00 the next day". */
export function shiftTimes(shift: Pick<Shift, 'startsAt' | 'endsAt' | 'crossesMidnight'>): string {
  return `${hhmm(shift.startsAt)} to ${hhmm(shift.endsAt)}${shift.crossesMidnight ? ' the next day' : ''}`;
}

export function ShiftsScreen() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canManage = hasPermission(user, Permissions.adminOrg);
  const { data, error } = useQuery({ ...shiftsQuery, enabled: canManage });
  const [editing, setEditing] = useState<Shift | 'new' | null>(null);
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ shift: Shift; error: unknown }>();
  const [busy, setBusy] = useState<string>();

  useEffect(() => {
    document.title = 'Shifts — Authority Records';
  }, []);

  const refresh = () => queryClient.invalidateQueries({ queryKey: adminKeys.shifts });
  const toggle = async (shift: Shift) => {
    if (busy) return;
    setBusy(shift.id);
    setProblem(undefined);
    setNotice(undefined);
    try {
      await (shift.isActive ? deactivateShift(shift.id) : reactivateShift(shift.id));
      await refresh();
      setNotice(shift.isActive ? `${shift.name} is deactivated: nobody new can be assigned to it.` : `${shift.name} is active again.`);
    } catch (e) {
      setProblem({ shift, error: e });
      void refresh();
    } finally {
      setBusy(undefined);
    }
  };

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Shifts"
        meta="Times on the 24-hour clock, in the agency's time zone"
        actions={
          canManage && (
            <Button variant="primary" onPress={() => setEditing('new')}>
              <Plus aria-hidden="true" />
              New shift
            </Button>
          )
        }
      />
      <p className={styles.note}>
        A unit assignment can name the shift a person works. A shift that ends before it starts runs past midnight.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem && (
        <ProblemMessage
          error={problem.error}
          action={problem.shift.isActive ? `Could not deactivate ${problem.shift.name}` : `Could not reactivate ${problem.shift.name}`}
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {!canManage ? (
        <p className={styles.note}>Your role cannot manage the agency's shifts.</p>
      ) : error ? (
        <ProblemMessage error={error} action="Could not load the shifts" />
      ) : !data ? (
        <p role="status">Loading the shifts…</p>
      ) : data.length === 0 ? (
        <p className={styles.note}>The agency has no shifts yet.</p>
      ) : (
        <ul className={styles.cards} aria-label="Shifts">
          {data.map((s) => (
            <li key={s.id} className={styles.card}>
              <h2 className={styles.cardTitle}>{s.name}</h2>
              <p className={styles.cardMeta}>
                <strong>{s.isActive ? 'Active' : 'Inactive'}</strong> · {shiftTimes(s)}
                {s.crossesMidnight && (
                  <>
                    {' '}
                    <Moon aria-hidden="true" className={styles.inlineIcon} />
                  </>
                )}
              </p>
              <div className={styles.actions}>
                <Button onPress={() => setEditing(s)}>
                  <Pencil aria-hidden="true" />
                  Change <span className="sr-only">{s.name}</span>
                </Button>
                <Button onPress={() => void toggle(s)} isPending={busy === s.id}>
                  {s.isActive ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
                  {s.isActive ? 'Deactivate' : 'Reactivate'} <span className="sr-only">{s.name}</span>
                </Button>
              </div>
            </li>
          ))}
        </ul>
      )}
      {editing !== null && (
        <ShiftDialog
          shift={editing === 'new' ? undefined : editing}
          latest={editing === 'new' ? undefined : data?.find((s) => s.id === editing.id)}
          onCancel={() => setEditing(null)}
          onStarted={() => setNotice(undefined)}
          onRefused={() => void refresh()}
          onSaved={async (name) => {
            setEditing(null);
            await refresh();
            setNotice(`${name} is saved.`);
          }}
        />
      )}
    </>
  );
}

// The validator's property names, and the route's own for the times (OrganizationApiEndpoints.TimeOfDay).
const serverFields: Record<string, keyof ShiftValues> = { name: 'name', startsAt: 'startsAt', endsAt: 'endsAt' };

function ShiftDialog({
  shift,
  latest: listed,
  onCancel,
  onSaved,
  onStarted,
  onRefused,
}: {
  shift: Shift | undefined;
  /** The shift as the list now holds it: read again after a refusal, so a shift changed meanwhile shows here. */
  latest: Shift | undefined;
  onCancel: () => void;
  onSaved: (name: string) => Promise<void>;
  /** A save is under way. */
  onStarted: () => void;
  onRefused: () => void;
}) {
  // The version the form began from: every save sends it, so a shift changed meanwhile is refused until the user takes
  // the newest version, never overwritten with what they typed.
  const [base, setBase] = useState(shift);
  const latest = base && (listed ?? base);
  const stale = base !== undefined && latest !== undefined && latest.version !== base.version;
  const [values, setValues] = useState<ShiftValues>(() => shiftValues(shift));
  const formRef = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(formRef);
  const [errors, setErrors] = useState<FieldErrors<keyof ShiftValues>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const set = (field: keyof ShiftValues) => (value: string) => setValues((v) => ({ ...v, [field]: value }));
  const server = serverErrors(problem, serverFields);
  const fieldError = (field: keyof ShiftValues) => errors[field] ?? server?.fields[field];

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkShift(values);
    setErrors(found);
    if (Object.keys(found).length) {
      focusFirstInvalid();
      return;
    }
    setBusy(true);
    setProblem(undefined);
    onStarted();
    try {
      await (base ? updateShift(base.id, toUpdateShift(values, base)) : createShift(toCreateShift(values)));
      await onSaved(values.name.trim());
    } catch (err) {
      setProblem(err);
      const server = serverErrors(err, serverFields);
      if (!server) onRefused();
      else if (Object.keys(server.fields).length) focusFirstInvalid();
    } finally {
      setBusy(false);
    }
  };
  const showNewest = () => {
    if (!latest) return;
    setBase(latest);
    setValues(shiftValues(latest));
    setErrors({});
    setProblem(undefined);
    // The button goes with the notice: the first field takes the focus, to start again.
    formRef.current?.querySelector<HTMLElement>('input')?.focus();
  };
  const other = problem !== undefined && !server ? problem : undefined;
  const overnight = crossesMidnight(values.startsAt, values.endsAt);

  return (
    <FormDialog isOpen title={base ? `Change "${base.name}"` : 'New shift'} onCancel={onCancel}>
      <form ref={formRef} onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <TextField
          label="Name"
          isRequired
          // The dialog opens to ask for the name (the dialog pattern), so the field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          value={values.name}
          onChange={set('name')}
          maxLength={limits.shiftName}
          error={fieldError('name')}
        />
        <TextField
          label="Starts at"
          isRequired
          description="HH:mm on the 24-hour clock, such as 06:00."
          mono
          placeholder="HH:mm"
          maxLength={5}
          value={values.startsAt}
          onChange={set('startsAt')}
          error={fieldError('startsAt')}
        />
        <TextField
          label="Ends at"
          isRequired
          description={
            overnight ? 'Before the start: the shift ends the next day.' : 'HH:mm on the 24-hour clock. Before the start, it ends the next day.'
          }
          mono
          placeholder="HH:mm"
          maxLength={5}
          value={values.endsAt}
          onChange={set('endsAt')}
          error={fieldError('endsAt')}
        />
        {server && server.other.length > 0 && (
          <StatusMessage kind="error" title="Could not save the shift">
            {server.other.map((m) => (
              <p key={m}>{m}</p>
            ))}
          </StatusMessage>
        )}
        {other !== undefined && <ProblemMessage error={other} action="Could not save the shift" />}
        {stale && (
          <StatusMessage
            kind="warning"
            title="Someone else changed this shift meanwhile"
            actions={<Button onPress={showNewest}>Show the newest version</Button>}
          >
            <p>Saving what is on screen is refused. Show the newest version, then make your change again.</p>
          </StatusMessage>
        )}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            Save
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
