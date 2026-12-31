// A person of the agency (roadmap 1.3R, PR 2b and PR 7): their roles with dates (R11), whether they are agency personnel (R27), their
// unit assignments with dates and their badge number, and what they may do today. The screen is sections, each shown to its own
// permission (R23): roles and the marker to admin.users, read-only to audit.read; units and the badge number to admin.org; effective
// access to admin.roles or audit.read. Who the person is comes from whichever of those reads the reader may make, one person's each,
// never from a list of everybody. Nobody changes their own (1.3 PR 3, D27): on one's own screen the sections are read-only, and the
// server refuses it anyway. Dates are agency-local; "today" is the agency's (dates.ts). The server is the authority on every rule and
// words every refusal.
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { CalendarX, Plus, Undo2 } from 'lucide-react';
import { z } from 'zod';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { SelectField, TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { NotFoundScreen } from '../../layout/NotFoundScreen';
import {
  adminKeys,
  assignUser,
  cancelAssignment,
  endAssignment,
  personQuery,
  personRolesQuery,
  refreshPerson,
  setBadgeNumber,
  shiftsQuery,
  unitsQuery,
  userAssignmentsQuery,
  type PersonRoles as PersonRolesDto,
  type Personnel,
  type UnitAssignment,
} from './api';
import { notConfirmed, useConfirmedChange } from './ConfirmRestrictedAccessDialog';
import {
  AssignmentKind,
  AssignmentPosition,
  NO_SHIFT,
  assignmentDates,
  assignmentServerFields,
  assignmentState,
  assignmentValues,
  canCancel,
  canEnd,
  checkAssignment,
  checkEnd,
  endServerFields,
  inHistoryOrder,
  kindName,
  positionName,
  stateName,
  toAssignUser,
  toEndAssignment,
  type AssignmentValues,
  type EndValues,
} from './assignmentForm';
import { formatDate, todayIn } from './dates';
import { PersonAccess } from './PersonAccess';
import { AffiliationSection } from './PersonAffiliation';
import { ChangeableRoles } from './PersonRoleChanges';
import { PersonRoles } from './PersonRoles';
import { serverErrors, type FieldErrors } from './structureForms';
import { shiftTimes } from './ShiftsScreen';
import { unitPath } from './unitTree';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import styles from './admin.module.css';
import personStyles from './person.module.css';

const isGuid = (value: string) => z.guid().safeParse(value).success;

const isNotFound = (error: unknown) => isProblem(error) && error.code === ProblemCodes.notFound;

export function PersonScreen({ userId: address }: { userId: string }) {
  const user = useCurrentUser();
  const canOrg = hasPermission(user, Permissions.adminOrg);
  const canUsers = hasPermission(user, Permissions.adminUsers);
  const canAudit = hasPermission(user, Permissions.auditRead);
  const accessReader = hasPermission(user, Permissions.adminRoles) ? 'manager' : canAudit ? 'reviewer' : undefined;
  const valid = isGuid(address);
  // An id in the address may come in capitals; the server writes it in lower case.
  const userId = address.toLowerCase();
  const self = userId === user.userId.toLowerCase();

  const personnel = useQuery({ ...personQuery(userId), enabled: canOrg && valid });
  const managed = useQuery({ ...personRolesQuery(userId, 'manager'), enabled: canUsers && valid });
  // Whoever reviews access reads more people than they manage: a jurisdiction administrator is one a Super user manages.
  const reviewed = useQuery({
    ...personRolesQuery(userId, 'reviewer'),
    enabled: canAudit && valid && (!canUsers || isNotFound(managed.error)),
  });
  const person = personnel.data;
  const roles = managed.data ?? reviewed.data;
  const name = person?.displayName ?? roles?.displayName;
  const isActive = person?.isActive ?? roles?.isActive ?? true;
  // The server refuses all three on its own: nobody changes their own, nor a demo account's, nor somebody's they do not manage.
  const canChange = managed.data !== undefined && !self && !managed.data.isProtectedDemoAccount;

  useEffect(() => {
    if (name) document.title = `${name} — Authority Records`;
  }, [name]);

  const reads = [canOrg && personnel, canUsers && managed, reviewed.isEnabled && reviewed].filter(
    (read) => read !== false,
  );
  // An address that names nobody in the agency is a page that does not exist, as any record's: every read the reader may make says so.
  if (!valid || (reads.length > 0 && reads.every((read) => isNotFound(read.error)))) return <NotFoundScreen />;
  // The route lets in nobody else; a role changed mid-session lands here rather than waiting forever.
  if (reads.length === 0)
    return (
      <>
        <PageHeader eyebrow="Personnel" title="Person" />
        <p className={styles.note}>Your role cannot open the agency's personnel.</p>
      </>
    );
  if (!name) {
    const failed = reads.find((read) => read.error && !isNotFound(read.error));
    // The heading mounts with the person's name, so the focus a navigation gives it lands on the name.
    if (!failed || reads.some((read) => read.isFetching)) return <p aria-busy="true">Loading the person…</p>;
    return (
      <>
        <PageHeader eyebrow="Personnel" title="Person" />
        <ProblemMessage error={failed.error} action="Could not load this person" />
      </>
    );
  }

  return (
    <>
      <PageHeader
        eyebrow="Personnel"
        title={name}
        meta={person ? personLine(person) : isActive ? 'Active account' : 'Inactive account'}
      />
      <p className={styles.note}>
        {canOrg || canAudit ? (
          // Back to the list as it showed this person: an inactive account is listed only when asked for.
          <Link to="/admin/personnel" search={isActive ? {} : { inactive: true }} className={personStyles.back}>
            All personnel
          </Link>
        ) : (
          <Link to="/admin/users" className={personStyles.back}>
            All users
          </Link>
        )}
      </p>
      <div className={personStyles.columns}>
        <div className={personStyles.column}>
          {(canUsers || canAudit) && (
            <RolesSection
              roles={roles}
              error={managed.error && !isNotFound(managed.error) ? managed.error : reviewed.error}
              isManaged={managed.data !== undefined}
              canChange={canChange}
              // Told by the review where the reader may read it, by the personnel row otherwise.
              isJurisdictionAdministrator={(roles?.hasHomeAgency ?? person?.hasHomeAgency) === false}
              canManageUsers={canUsers}
              // With no review to read instead, the answer that they are not the reader's to manage is the last there is.
              isUnread={!canAudit && isNotFound(managed.error)}
              self={self}
            />
          )}
          {person && <UnitAssignments person={person} self={self} />}
          {/* Said, not left out: a section that is missing reads as one the reader may not open. */}
          {!person && personnel.error && !isNotFound(personnel.error) && (
            <ProblemMessage error={personnel.error} action="Could not load their unit assignments and badge number" />
          )}
        </div>
        <div className={personStyles.column}>
          {roles && (
            <AffiliationSection
              roles={roles}
              canMark={canChange && roles.hasHomeAgency}
              why={canUsers ? whyNotMarked(roles, self) : undefined}
            />
          )}
          {person && <BadgeNumber person={person} self={self} />}
        </div>
      </div>
      {accessReader && <PersonAccess userId={userId} name={name} reader={accessReader} />}
    </>
  );
}

/** The roles section (admin.users, or read-only audit.read): what it can't show or change, it says why. */
function RolesSection({
  roles,
  error,
  isManaged,
  canChange,
  isJurisdictionAdministrator,
  canManageUsers,
  isUnread,
  self,
}: {
  roles: PersonRolesDto | undefined;
  /** A read that failed for another reason than that the reader does not manage the person. */
  error: unknown;
  /** Whether the reader manages the person's roles, as the server answered. */
  isManaged: boolean;
  canChange: boolean;
  isJurisdictionAdministrator: boolean;
  canManageUsers: boolean;
  /** No read the reader may make will tell the roles. */
  isUnread: boolean;
  self: boolean;
}) {
  const settings = useAgencySettings();
  const headingId = 'roles-heading';
  // A jurisdiction administrator first, on their own page too: no other administrator changes their roles.
  const why = !canManageUsers
    ? undefined
    : isJurisdictionAdministrator && !isManaged
      ? 'A jurisdiction administrator, whose roles only a Super user manages.'
      : self
        ? 'Nobody changes their own roles: another administrator does.'
        : roles?.isProtectedDemoAccount
          ? 'A demo account keeps its roles while the demo is on.'
          : isManaged || (!roles && !isUnread)
            ? undefined
            : 'You do not manage this person’s roles.';
  // The settings say only which zone a role was given in and what ends soon: a role of the agency's own may not read them
  // (config.read), and whoever holds it still sees the roles, and changes them where the server lets them. Not `error`,
  // which a later read of a query with no data clears: that would take the roles, and an open dialog, off the page.
  const settingsRead = settings.data !== undefined || settings.isFetched;
  // The roles stay on the page when a later read of them fails: said, since a change just made may not show.
  const stale = roles !== undefined && Boolean(error) && !isNotFound(error) && (
    <ProblemMessage error={error} action="Could not read the roles again, so they may have changed" />
  );
  // Focusable from script only: it takes the focus when a change takes away the button that opened its dialog.
  const heading = (
    <h2 id={headingId} className={personStyles.sectionTitle} tabIndex={-1}>
      Roles
    </h2>
  );
  if (canChange && roles && settingsRead)
    return (
      <section className={personStyles.section} aria-labelledby={headingId}>
        {stale}
        <ChangeableRoles roles={roles} settings={settings.data} heading={heading} headingId={headingId} />
      </section>
    );
  return (
    <section className={personStyles.section} aria-labelledby={headingId}>
      {heading}
      {why && <p className={personStyles.note}>{why}</p>}
      {stale}
      {error && !roles && !isNotFound(error) ? (
        <ProblemMessage error={error} action="Could not load the roles" />
      ) : roles && settingsRead ? (
        <PersonRoles roles={roles} settings={settings.data} />
      ) : !roles && isNotFound(error) ? (
        // The review leaves out somebody of another jurisdiction whom the personnel list has.
        !why && (
          <p className={personStyles.note}>
            The access review does not cover this person, so their roles are not shown.
          </p>
        )
      ) : (
        !why && <p role="status">Loading the roles…</p>
      )}
    </section>
  );
}

/** Why somebody who manages users marks nobody here; a jurisdiction administrator's row says it in place of the marker. */
function whyNotMarked(roles: PersonRolesDto, self: boolean): string | undefined {
  if (!roles.hasHomeAgency) return undefined;
  if (self) return 'Nobody marks themselves: another administrator does, or a jurisdiction administrator.';
  if (roles.isProtectedDemoAccount) return 'A demo account is not marked while the demo is on.';
  return undefined;
}

function personLine(p: Personnel): string {
  const account = p.isActive ? 'Active account' : 'Inactive account';
  return `${account} · ${p.primaryUnitName ? `Primary unit today: ${p.primaryUnitName}` : 'No primary unit today'}`;
}

/**
 * The person's badge or ID number in the agency (admin.org, post-MVP item 1): a report that names them as an officer
 * copies it. Read-only on one's own screen; the server refuses it anyway, and words a number someone else has.
 */
function BadgeNumber({ person, self }: { person: Personnel; self: boolean }) {
  const queryClient = useQueryClient();
  const headingId = 'badge-number-heading';
  const current = person.badgeNumber ?? '';
  // What is typed, or null while nothing is: the box then shows the number as stored, refreshed after a save or a change
  // made elsewhere.
  const [typed, setTyped] = useState<string | null>(null);
  const value = typed ?? current;
  useReportUnsaved(value !== current);
  const [saving, setSaving] = useState(false);
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (saving) return;
    setSaving(true);
    setNotice(undefined);
    setProblem(undefined);
    const next = value.trim() === '' ? null : value;
    try {
      await setBadgeNumber(person.userId, next);
      await queryClient.invalidateQueries({ queryKey: adminKeys.personnel });
      setTyped(null);
      setNotice(
        next
          ? `${person.displayName}'s badge or ID number is saved.`
          : `${person.displayName}'s badge or ID number is cleared.`,
      );
    } catch (error) {
      setProblem(error);
    } finally {
      setSaving(false);
    }
  };

  return (
    <section className={personStyles.section} aria-labelledby={headingId}>
      <h2 id={headingId} className={personStyles.sectionTitle}>
        Badge or ID number
      </h2>
      {self ? (
        <p className={personStyles.note}>
          {current ? `Yours is ${current}. ` : 'You have none yet. '}Nobody sets their own: another administrator does.
        </p>
      ) : (
        <form onSubmit={(e) => void save(e)} className={personStyles.fieldRow} aria-labelledby={headingId}>
          <TextField
            label="Badge or ID number"
            help="Copied onto a report that names this person as an officer. Leave it empty to clear it."
            mono
            maxLength={20}
            autoCapitalize="characters"
            spellCheck={false}
            value={value}
            onChange={setTyped}
          />
          <Button type="submit" isDisabled={saving || value.trim() === current}>
            {saving ? 'Saving…' : 'Save badge or ID number'}
          </Button>
        </form>
      )}
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not save the badge or ID number"
          onDismiss={() => setProblem(undefined)}
        />
      )}
    </section>
  );
}

/** The unit assignments section (admin.org): the history newest first, and the changes for someone else's. */
function UnitAssignments({ person, self }: { person: Personnel; self: boolean }) {
  const settings = useAgencySettings();
  const headingId = 'unit-assignments-heading';
  // Focusable from script only: it takes the focus when a change takes away the button that opened its dialog.
  const heading = (
    <h2 id={headingId} className={personStyles.sectionTitle} tabIndex={-1}>
      Unit assignments
    </h2>
  );
  return (
    <section className={personStyles.section} aria-labelledby={headingId}>
      {(settings.error || !settings.data) && heading}
      {settings.error ? (
        <ProblemMessage error={settings.error} action="Could not read the agency's time zone" />
      ) : !settings.data ? (
        <p role="status">Loading the agency's date…</p>
      ) : (
        <AssignmentHistory
          person={person}
          self={self}
          today={todayIn(settings.data.timeZoneId)}
          headingId={headingId}
          heading={heading}
        />
      )}
    </section>
  );
}

type Pending =
  { kind: 'add' } | { kind: 'end'; assignment: UnitAssignment } | { kind: 'cancel'; assignment: UnitAssignment };

function AssignmentHistory({
  person,
  self,
  today,
  headingId,
  heading,
}: {
  person: Personnel;
  self: boolean;
  today: string;
  heading: ReactNode;
  /** The section's heading: the focus goes there when a change takes away the button that opened its dialog. */
  headingId: string;
}) {
  const queryClient = useQueryClient();
  const assignments = useQuery(userAssignmentsQuery(person.userId));
  const [pending, setPending] = useState<Pending>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  // The assignment being cancelled: its button shows it, and no second change starts meanwhile.
  const [cancelling, setCancelling] = useState<string>();

  // The person's assignments and the list's primary unit (both under personnel), what they may do through their units, and members on
  // a date (under units).
  const refresh = () =>
    Promise.all([
      refreshPerson(queryClient, person.userId),
      queryClient.invalidateQueries({ queryKey: adminKeys.units }),
    ]);
  const changed = async (message: string) => {
    setPending(undefined);
    await refresh();
    setNotice(message);
  };
  // After an end or a cancellation the card's buttons may be gone, and the focus with them: the section's heading takes
  // it, beside the notice. (After an addition the focus goes back to "Add an assignment", which stays.)
  const focusSection = () => focusAfterDialog(() => document.getElementById(headingId));

  const cancel = async (a: UnitAssignment) => {
    if (cancelling) return;
    setCancelling(a.id);
    setPending(undefined);
    setProblem(undefined);
    setNotice(undefined);
    try {
      await cancelAssignment(a.id, a.version);
      await changed(`The assignment to ${a.unitName} from ${formatDate(a.startsOn)} is cancelled.`);
    } catch (e) {
      setProblem({ error: e, action: `Could not cancel the assignment to ${a.unitName}` });
      void refresh();
    } finally {
      setCancelling(undefined);
      focusSection();
    }
  };

  const history = assignments.data ? inHistoryOrder(assignments.data) : [];
  return (
    <>
      <div className={personStyles.sectionHead}>
        {heading}
        {!self && (
          <Button
            onPress={() => {
              setNotice(undefined);
              setProblem(undefined);
              setPending({ kind: 'add' });
            }}
          >
            <Plus aria-hidden="true" />
            Add an assignment
          </Button>
        )}
      </div>
      {self && <p className={personStyles.note}>Nobody changes their own assignments: another administrator does.</p>}
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}
      {assignments.error ? (
        <ProblemMessage error={assignments.error} action="Could not load the assignments" />
      ) : !assignments.data ? (
        <p role="status">Loading the assignments…</p>
      ) : history.length === 0 ? (
        <p className={personStyles.note}>{person.displayName} has never been assigned to a unit.</p>
      ) : (
        <ul className={styles.cards} aria-label={`Unit assignments of ${person.displayName}`}>
          {history.map((a) => {
            const state = assignmentState(a, today);
            const which = `the assignment to ${a.unitName} from ${formatDate(a.startsOn)}`;
            return (
              <li
                key={a.id}
                className={state === 'cancelled' || state === 'ended' ? `${styles.card} ${styles.past}` : styles.card}
              >
                <h3 className={styles.cardTitle}>{a.unitName}</h3>
                <p className={styles.cardMeta}>
                  <strong>{stateName[state]}</strong> · {assignmentDates(a)}
                </p>
                <p className={styles.cardMeta}>
                  {[positionName(a.position), kindName(a.kind), a.shiftName ? `${a.shiftName} shift` : 'No shift'].join(
                    ' · ',
                  )}
                </p>
                {!self && (canEnd(a, today) || canCancel(a, today)) && (
                  <div className={styles.actions}>
                    {canEnd(a, today) && (
                      <Button
                        onPress={() => {
                          setNotice(undefined);
                          setProblem(undefined);
                          setPending({ kind: 'end', assignment: a });
                        }}
                      >
                        <CalendarX aria-hidden="true" />
                        {a.endsOn ? 'Change the end' : 'End'} <span className="sr-only">of {which}</span>
                      </Button>
                    )}
                    {canCancel(a, today) && (
                      <Button
                        isPending={cancelling === a.id}
                        onPress={() => {
                          setNotice(undefined);
                          setProblem(undefined);
                          setPending({ kind: 'cancel', assignment: a });
                        }}
                      >
                        <Undo2 aria-hidden="true" />
                        Cancel <span className="sr-only">{which}</span>
                      </Button>
                    )}
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      )}
      {pending?.kind === 'add' && (
        <AssignDialog
          person={person}
          today={today}
          onCancel={() => setPending(undefined)}
          onRefused={() => void refresh()}
          onSaved={changed}
        />
      )}
      {pending?.kind === 'end' && (
        <EndDialog
          // As read last: after a refusal because somebody else changed it, the dialog shows it as it is now and sends that version.
          assignment={assignments.data?.find((a) => a.id === pending.assignment.id) ?? pending.assignment}
          today={today}
          onCancel={() => setPending(undefined)}
          onRefused={() => void refresh()}
          onSaved={async (message) => {
            await changed(message);
            focusSection();
          }}
        />
      )}
      <ConfirmDialog
        isOpen={pending?.kind === 'cancel'}
        title={pending?.kind === 'cancel' ? `Cancel the assignment to ${pending.assignment.unitName}?` : ''}
        confirmLabel="Cancel the assignment"
        cancelLabel="Keep it"
        onCancel={() => setPending(undefined)}
        onConfirm={() => pending?.kind === 'cancel' && void cancel(pending.assignment)}
      >
        {pending?.kind === 'cancel' && (
          <p>
            It starts on {formatDate(pending.assignment.startsOn)}. Cancelled, it never takes effect, and it stays in
            the history as cancelled.
          </p>
        )}
      </ConfirmDialog>
    </>
  );
}

const positionOptions = [
  { id: String(AssignmentPosition.Member), label: positionName(AssignmentPosition.Member) },
  { id: String(AssignmentPosition.Supervisor), label: positionName(AssignmentPosition.Supervisor) },
];
const kindOptions = [
  { id: String(AssignmentKind.Primary), label: kindName(AssignmentKind.Primary) },
  { id: String(AssignmentKind.Temporary), label: kindName(AssignmentKind.Temporary) },
];

function AssignDialog({
  person,
  today,
  onCancel,
  onSaved,
  onRefused,
}: {
  person: Personnel;
  today: string;
  onCancel: () => void;
  onSaved: (notice: string) => Promise<void>;
  /** A refusal other than a field's: the assignments are read again, so the next try starts from what they are now. */
  onRefused: () => void;
}) {
  const units = useQuery(unitsQuery);
  const shifts = useQuery(shiftsQuery);
  const [values, setValues] = useState<AssignmentValues>(() => assignmentValues(today));
  const formRef = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(formRef);
  const [errors, setErrors] = useState<FieldErrors<keyof AssignmentValues>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const set = (field: keyof AssignmentValues) => (value: string) => setValues((v) => ({ ...v, [field]: value }));
  const confirmed = useConfirmedChange();
  const server = serverErrors(problem, assignmentServerFields);
  const fieldError = (field: keyof AssignmentValues) => errors[field] ?? server?.fields[field];

  // New assignments go to active units and shifts only (Personnel.Assign).
  const unitOptions = (units.data ?? [])
    .filter((u) => u.isActive)
    .map((u) => ({ id: u.id, label: unitPath(units.data ?? [], u.id) }));
  const shiftOptions = [
    { id: NO_SHIFT, label: 'No shift' },
    ...(shifts.data ?? []).filter((s) => s.isActive).map((s) => ({ id: s.id, label: `${s.name} (${shiftTimes(s)})` })),
  ];

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkAssignment(values);
    setErrors(found);
    if (Object.keys(found).length) {
      focusFirstInvalid();
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      // A unit a module is limited to, or one beneath it, opens that module to the person (R10).
      const saved = await confirmed.run((confirmRestrictedAccess) =>
        assignUser(person.userId, { ...toAssignUser(values), confirmRestrictedAccess }),
      );
      if (saved === notConfirmed) return;
      const unit = unitOptions.find((u) => u.id === values.unit)?.label ?? 'the unit';
      await onSaved(`${person.displayName} is assigned to ${unit} from ${formatDate(values.startsOn)}.`);
    } catch (err) {
      setProblem(err);
      const refused = serverErrors(err, assignmentServerFields);
      if (!refused) onRefused();
      else if (Object.keys(refused.fields).length) focusFirstInvalid();
    } finally {
      setBusy(false);
    }
  };
  const other = problem !== undefined && !server ? problem : undefined;

  return (
    <FormDialog isOpen title={`Assign ${person.displayName} to a unit`} onCancel={onCancel}>
      <form ref={formRef} onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {units.error ? (
          <ProblemMessage error={units.error} action="Could not load the units" />
        ) : !units.data ? (
          <p role="status">Loading the units…</p>
        ) : unitOptions.length === 0 ? (
          <p className={styles.note}>The agency has no active unit yet: add one on the Units screen first.</p>
        ) : (
          <SelectField
            label="Unit"
            isRequired
            placeholder="Choose a unit"
            description="Only active units take new assignments."
            options={unitOptions}
            selectedKey={values.unit || undefined}
            onSelectionChange={set('unit')}
            error={fieldError('unit')}
          />
        )}
        <SelectField
          label="Position"
          isRequired
          options={positionOptions}
          selectedKey={values.position}
          onSelectionChange={set('position')}
          error={fieldError('position')}
        />
        <SelectField
          label="Kind"
          isRequired
          help="A person has one primary assignment on any day; temporary ones go beside it."
          options={kindOptions}
          selectedKey={values.kind}
          onSelectionChange={set('kind')}
          error={fieldError('kind')}
        />
        {shifts.error ? (
          <ProblemMessage error={shifts.error} action="Could not load the shifts" />
        ) : (
          <SelectField
            label="Shift"
            description="Optional. Only active shifts are offered."
            options={shiftOptions}
            selectedKey={values.shift}
            onSelectionChange={set('shift')}
            error={fieldError('shift')}
          />
        )}
        <TextField
          label="Starts on"
          type="date"
          isRequired
          value={values.startsOn}
          onChange={set('startsOn')}
          error={fieldError('startsOn')}
        />
        <TextField
          label="Ends on"
          type="date"
          help="Its last day. Leave it empty for an assignment with no end."
          value={values.endsOn}
          onChange={set('endsOn')}
          error={fieldError('endsOn')}
        />
        {server && server.other.length > 0 && (
          <StatusMessage kind="error" title="Could not add the assignment">
            {server.other.map((m) => (
              <p key={m}>{m}</p>
            ))}
          </StatusMessage>
        )}
        {other !== undefined && <ProblemMessage error={other} action="Could not add the assignment" />}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy} isDisabled={!units.data || unitOptions.length === 0}>
            Assign
          </Button>
        </div>
      </form>
      {confirmed.dialog}
    </FormDialog>
  );
}

function EndDialog({
  assignment,
  today,
  onCancel,
  onSaved,
  onRefused,
}: {
  assignment: UnitAssignment;
  today: string;
  onCancel: () => void;
  onSaved: (notice: string) => Promise<void>;
  onRefused: () => void;
}) {
  // Today, or the start for one that has not started yet; an end already set is where a change begins.
  const [values, setValues] = useState<EndValues>(() => ({
    endsOn: assignment.endsOn ?? (assignment.startsOn > today ? assignment.startsOn : today),
  }));
  const formRef = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(formRef);
  const [errors, setErrors] = useState<FieldErrors<keyof EndValues>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const confirmed = useConfirmedChange();
  const server = serverErrors(problem, endServerFields);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkEnd(values, assignment);
    setErrors(found);
    if (Object.keys(found).length) {
      focusFirstInvalid();
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      // A later last day gives the days between, as a new assignment would (R10).
      const saved = await confirmed.run((confirmRestrictedAccess) =>
        endAssignment(assignment.id, { ...toEndAssignment(values, assignment), confirmRestrictedAccess }),
      );
      if (saved === notConfirmed) return;
      await onSaved(`The assignment to ${assignment.unitName} ends on ${formatDate(values.endsOn)}, its last day.`);
    } catch (err) {
      setProblem(err);
      const refused = serverErrors(err, endServerFields);
      if (!refused) onRefused();
      else if (Object.keys(refused.fields).length) focusFirstInvalid();
    } finally {
      setBusy(false);
    }
  };
  const other = problem !== undefined && !server ? problem : undefined;

  return (
    <FormDialog isOpen title={`End the assignment to ${assignment.unitName}`} onCancel={onCancel}>
      <form ref={formRef} onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p className={styles.note}>
          {assignmentDates(assignment)}. The assignment holds through its last day: a day before today ends it at once.
        </p>
        <TextField
          label="Last day"
          type="date"
          isRequired
          // The dialog opens to ask for the day (the dialog pattern), so the field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          value={values.endsOn}
          onChange={(endsOn) => setValues({ endsOn })}
          error={errors.endsOn ?? server?.fields.endsOn}
        />
        {server && server.other.length > 0 && (
          <StatusMessage kind="error" title="Could not end the assignment">
            {server.other.map((m) => (
              <p key={m}>{m}</p>
            ))}
          </StatusMessage>
        )}
        {other !== undefined && <ProblemMessage error={other} action="Could not end the assignment" />}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            End the assignment
          </Button>
        </div>
      </form>
      {confirmed.dialog}
    </FormDialog>
  );
}
