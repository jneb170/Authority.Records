// A user's dialog: a new user, or a user's details (names, e-mail, primary agency, additional agencies, roles, and Active
// when editing), as the classic Users page's form had them, and an existing user's Delete, which asks first. The agencies offered are those the administrator may grant
// (`canGrant`); a user's agencies outside them are named and kept as they are. The server is the authority on every rule
// (own roles, giving only what one holds, taking a role from or reactivating a user who holds more, account takeover, a
// demo account's e-mail, roles and agencies, the agency's separation of duties): a refusal is shown as it comes, on
// its field for a 400 `validation`, else whole, and what was typed stays. Save (and its shortcut) sends; Cancel, Escape
// and Release ask first when something was changed, and so does leaving the page.
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { matchesBinding } from '../../layout/shortcuts';
import {
  createUser,
  deleteLeftTemplates,
  leftTemplatesQuery,
  updateUser,
  userKeys,
  type ManagedUser,
  type UserOptions,
} from './api';
import {
  checkUser,
  hasChanges,
  isNoAgency,
  limits,
  serverErrors,
  toCreateUser,
  toUpdateUser,
  userValues,
  type FieldErrors,
  type UserField,
  type UserValues,
} from './userForm';
import styles from './users.module.css';

export type UserDialogMode = { kind: 'create' } | { kind: 'edit'; user: ManagedUser };

export type UserSaved =
  { kind: 'created'; name: string; temporaryPassword: string } | { kind: 'updated'; name: string };

// The order the fields are shown in: the first with an error takes the focus after a refused save.
const fieldOrder: UserField[] = ['firstName', 'lastName', 'email', 'primaryAgencyId', 'agencyIds', 'roles'];

export function UserDialog({
  mode,
  options,
  isSelf = false,
  onCancel,
  onSaved,
  onDelete,
}: {
  mode: UserDialogMode;
  options: UserOptions;
  /** The administrator's own account: nobody changes their own roles (roadmap 1.3, D27), so they are shown, not offered. */
  isSelf?: boolean;
  onCancel: () => void;
  /** After a save. A new user's temporary password is passed on once, to show; the dialog keeps no copy. */
  onSaved: (saved: UserSaved) => Promise<void> | void;
  /** An existing user's deletion, once the administrator has confirmed it here. */
  onDelete?: (user: ManagedUser) => void;
}) {
  const user = mode.kind === 'edit' ? mode.user : undefined;
  const grantable = options.agencies.filter((a) => a.canGrant);
  const [original] = useState(() => userValues(user, grantable));
  const [values, setValues] = useState<UserValues>(original);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [askingDiscard, setAskingDiscard] = useState(false);
  const [askingDelete, setAskingDelete] = useState(false);
  const [focusAttempt, setFocusAttempt] = useState(0);
  const formRef = useRef<HTMLFormElement>(null);
  const id = useId();
  const fieldId = (field: UserField) => `${id}-${field}`;
  const hotkeys = useAgencySettings().data?.hotkeys;
  // The person's page is about the agency the session works in; the list has people of the reader's other agencies too.
  const currentUser = useCurrentUser();
  const { agencyId } = currentUser;
  // What a person may do is on their page only for whoever edits or reviews the roles (R23).
  const readsAccess =
    hasPermission(currentUser, Permissions.adminRoles) || hasPermission(currentUser, Permissions.auditRead);
  const isOfThisAgency = (u: ManagedUser) =>
    agencyId != null && (u.primaryAgencyId === agencyId || u.agencyIds.includes(agencyId));

  const dirty = hasChanges(values, original);
  const blocker = useUnsavedGuard(dirty && !busy);

  const server = serverErrors(problem);
  const fieldError = (field: UserField) => errors[field] ?? server?.fields[field];

  // After a refused save the focus goes to the first field marked invalid, once the errors are rendered.
  useEffect(() => {
    if (!focusAttempt) return;
    const first = fieldOrder.find((f) => errors[f] ?? server?.fields[f]);
    if (first) document.getElementById(fieldId(first))?.focus();
    // Only a new attempt moves the focus, never a render while the user types.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [focusAttempt]);

  const set =
    <K extends UserField>(field: K) =>
    (value: UserValues[K]) =>
      setValues((v) => ({ ...v, [field]: value }));
  const toggle = (field: 'roles' | 'agencyIds', item: string) => (selected: boolean) =>
    setValues((v) => ({
      ...v,
      [field]: selected ? [...v[field].filter((x) => x !== item), item] : v[field].filter((x) => x !== item),
    }));

  const cancel = () => {
    if (busy) return;
    if (dirty) setAskingDiscard(true);
    else onCancel();
  };

  const submit = async () => {
    if (busy) return;
    const found = checkUser(values);
    setErrors(found);
    if (Object.keys(found).length) {
      setProblem(undefined);
      setFocusAttempt((n) => n + 1);
      return;
    }
    setBusy(true);
    setProblem(undefined);
    const name = `${values.firstName.trim()} ${values.lastName.trim()}`;
    try {
      if (user) {
        await updateUser(user.id, toUpdateUser(values, user, grantable));
        await onSaved({ kind: 'updated', name });
      } else {
        const created = await createUser(toCreateUser(values));
        await onSaved({ kind: 'created', name, temporaryPassword: created.temporaryPassword });
      }
    } catch (err) {
      setProblem(err);
      if (serverErrors(err)) setFocusAttempt((n) => n + 1);
    } finally {
      setBusy(false);
    }
  };

  // The jurisdiction's Save and Release work inside the dialog too (the screen's hotkeys stop at a dialog); Escape, the
  // default Release, is the dialog's own cancel. Bound to the form, with the newest submit and cancel.
  const keys = useRef({ submit, cancel });
  useEffect(() => {
    keys.current = { submit, cancel };
  });
  useEffect(() => {
    const form = formRef.current;
    if (!form || !hotkeys) return;
    const onKeyDown = (event: globalThis.KeyboardEvent) => {
      if (event.defaultPrevented) return;
      if (matchesBinding(event, hotkeys.save)) {
        event.preventDefault();
        void keys.current.submit();
      } else if (event.key !== 'Escape' && matchesBinding(event, hotkeys.release)) {
        event.preventDefault();
        keys.current.cancel();
      }
    };
    form.addEventListener('keydown', onKeyDown);
    return () => form.removeEventListener('keydown', onKeyDown);
  }, [hotkeys]);

  const primaryOutside =
    user !== undefined && !isNoAgency(user.primaryAgencyId) && !grantable.some((a) => a.id === user.primaryAgencyId);
  const agencyName = (agencyId: string) => {
    const agency = options.agencies.find((a) => a.id === agencyId);
    return agency ? `${agency.name}${agency.isActive ? '' : ' (inactive)'}` : 'An agency outside your jurisdiction';
  };
  const otherAgencies = (user?.agencyIds ?? []).filter((a) => !grantable.some((g) => g.id === a));
  const roleNames = new Set(options.roles.map((r) => r.name));
  const otherRoles = values.roles.filter((r) => !roleNames.has(r));
  const other = problem !== undefined && !server ? problem : undefined;
  const title = user ? `Edit ${user.fullName}` : 'New user';

  return (
    <>
      <FormDialog isOpen title={title} onCancel={cancel}>
        <form
          ref={formRef}
          onSubmit={(e: FormEvent) => {
            e.preventDefault();
            void submit();
          }}
          noValidate
          className={styles.dialogForm}
        >
          <div className={styles.fieldRow}>
            <TextField
              id={fieldId('firstName')}
              label="First name"
              isRequired
              // The dialog opens to ask for the user (the dialog pattern), so the first field takes the focus.
              // eslint-disable-next-line jsx-a11y/no-autofocus
              autoFocus
              autoComplete="off"
              value={values.firstName}
              onChange={set('firstName')}
              maxLength={limits.name}
              error={fieldError('firstName')}
            />
            <TextField
              id={fieldId('lastName')}
              label="Last name"
              isRequired
              autoComplete="off"
              value={values.lastName}
              onChange={set('lastName')}
              maxLength={limits.name}
              error={fieldError('lastName')}
            />
          </div>
          <TextField
            id={fieldId('email')}
            label="Email"
            type="email"
            isRequired
            autoComplete="off"
            description="The address the user signs in with."
            value={values.email}
            onChange={set('email')}
            maxLength={limits.email}
            error={fieldError('email')}
          />
          {primaryOutside && user ? (
            <TextField
              id={fieldId('primaryAgencyId')}
              label="Primary agency"
              isReadOnly
              value={agencyName(user.primaryAgencyId)}
              description="Outside the agencies where you manage users: it is kept as it is."
              error={fieldError('primaryAgencyId')}
            />
          ) : (
            <SelectField
              id={fieldId('primaryAgencyId')}
              label="Primary agency"
              isRequired
              placeholder="Choose an agency"
              options={grantable.map((a) => ({ id: a.id, label: agencyName(a.id) }))}
              selectedKey={values.primaryAgencyId || undefined}
              onSelectionChange={set('primaryAgencyId')}
              error={fieldError('primaryAgencyId')}
            />
          )}
          <fieldset
            id={fieldId('agencyIds')}
            tabIndex={-1}
            className={styles.group}
            aria-describedby={fieldError('agencyIds') ? `${fieldId('agencyIds')}-error` : undefined}
          >
            <legend className={styles.legend}>Additional agencies</legend>
            {grantable.length === 0 ? (
              <p className={styles.note}>You belong to no agency you can give.</p>
            ) : (
              <div className={styles.checks}>
                {grantable.map((a) => (
                  <CheckboxField
                    key={a.id}
                    label={agencyName(a.id)}
                    isSelected={values.agencyIds.includes(a.id)}
                    onChange={toggle('agencyIds', a.id)}
                  />
                ))}
              </div>
            )}
            {otherAgencies.length > 0 && (
              <p className={styles.note}>
                Also a member of {otherAgencies.map(agencyName).join(', ')}: outside the agencies where you manage
                users, kept as they are.
              </p>
            )}
            {fieldError('agencyIds') && (
              <p id={`${fieldId('agencyIds')}-error`} className={styles.fieldError}>
                {fieldError('agencyIds')}
              </p>
            )}
          </fieldset>
          <fieldset
            id={fieldId('roles')}
            tabIndex={-1}
            className={styles.group}
            aria-describedby={fieldError('roles') ? `${fieldId('roles')}-error` : undefined}
          >
            <legend className={styles.legend}>
              Roles
              <span aria-hidden="true" className={styles.required}>
                *
              </span>
              <span className="sr-only">&nbsp;(required)</span>
            </legend>
            <div className={styles.checks}>
              {options.roles.map((r) => (
                <CheckboxField
                  key={r.name}
                  label={r.displayName}
                  isSelected={values.roles.includes(r.name)}
                  onChange={toggle('roles', r.name)}
                  isReadOnly={isSelf}
                />
              ))}
            </div>
            {isSelf && (
              <p className={styles.note}>You can't change your own roles: another administrator changes them.</p>
            )}
            {otherRoles.length > 0 && (
              <p className={styles.note}>Also holds {otherRoles.join(', ')}, which is not given here: kept as it is.</p>
            )}
            {user && isOfThisAgency(user) && (
              <p className={styles.note}>
                A role for some days
                {readsAccess
                  ? ', one of your agency’s own, and what they may do are'
                  : ' and one of your agency’s own are'}{' '}
                on{' '}
                <Link to="/admin/personnel/$userId" params={{ userId: user.id }}>
                  {user.fullName}’s page
                </Link>
                . A role given there stays when the same one is taken away here.
              </p>
            )}
            {fieldError('roles') && (
              <p id={`${fieldId('roles')}-error`} className={styles.fieldError}>
                {fieldError('roles')}
              </p>
            )}
          </fieldset>
          {user && (
            <CheckboxField label="Active" isSelected={values.isActive} onChange={set('isActive')} isReadOnly={isSelf} />
          )}
          {user && !isSelf && <LeftTemplates user={user} />}
          {user && isSelf && (
            <p className={styles.note}>
              You can't deactivate or delete your own account: another administrator does that.
            </p>
          )}
          {!user && (
            <p className={styles.note}>A temporary password is made for the new user and shown once when you save.</p>
          )}
          {server && server.other.length > 0 && (
            <StatusMessage kind="error" title="Could not save the user">
              {server.other.map((m) => (
                <p key={m}>{m}</p>
              ))}
            </StatusMessage>
          )}
          {other !== undefined && <ProblemMessage error={other} action="Could not save the user" />}
          <div className={styles.dialogActions}>
            {user && onDelete && !isSelf && (
              <Button
                variant="danger"
                className={styles.deleteButton}
                onPress={() => setAskingDelete(true)}
                isDisabled={busy}
              >
                Delete user
              </Button>
            )}
            <Button onPress={cancel} isDisabled={busy}>
              Cancel
            </Button>
            <Button type="submit" variant="primary" isPending={busy}>
              Save
            </Button>
          </div>
        </form>
      </FormDialog>
      <ConfirmDialog
        isOpen={askingDiscard}
        title="Discard your changes?"
        confirmLabel="Discard"
        cancelLabel="Keep editing"
        onCancel={() => setAskingDiscard(false)}
        onConfirm={() => {
          setAskingDiscard(false);
          onCancel();
        }}
      >
        The changes to {user ? user.fullName : 'the new user'} are not saved.
      </ConfirmDialog>
      {user && onDelete && (
        <ConfirmDialog
          isOpen={askingDelete}
          title="Delete User"
          confirmLabel="Delete"
          onCancel={() => setAskingDelete(false)}
          onConfirm={() => {
            // Closed before sending, so a second press cannot send it again.
            setAskingDelete(false);
            onDelete(user);
          }}
        >
          {`Permanently delete user "${user.fullName}"? This cannot be undone. Any narrative templates they kept for themselves are deleted too.`}
        </ConfirmDialog>
      )}
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving the user?"
        confirmLabel="Leave"
        cancelLabel="Stay"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        The changes to {user ? user.fullName : 'the new user'} are not saved. Leaving discards them.
      </ConfirmDialog>
    </>
  );
}

/**
 * The narrative templates somebody who has left kept for themselves (roadmap 3.11 PR 13b): only they could read or delete them, so
 * the administrator deletes them without being shown one. Nothing for somebody who still writes reports, or who left none.
 */
function LeftTemplates({ user }: { user: ManagedUser }) {
  const queryClient = useQueryClient();
  const { data, error } = useQuery(leftTemplatesQuery(user.id));
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [isDone, setIsDone] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const said = useRef<HTMLParagraphElement>(null);

  const remove = async () => {
    setAsking(false);
    setBusy(true);
    setProblem(undefined);
    try {
      await deleteLeftTemplates(user.id);
      await queryClient.invalidateQueries({ queryKey: userKeys.templates(user.id) });
      setIsDone(true);
      // The button went with the templates.
      focusAfterDialog(() => said.current);
    } catch (e) {
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };

  if (error) return <ProblemMessage error={error} action="Could not check for narrative templates they left" />;
  if (isDone)
    return (
      <p ref={said} tabIndex={-1} role="status" className={styles.note}>
        Their narrative templates are deleted.
      </p>
    );
  const count = data?.count ?? 0;
  if (count === 0) return null;
  return (
    <div className={styles.group}>
      <p className={styles.note}>
        {user.firstName} {user.lastName} no longer writes reports and left {count} narrative{' '}
        {count === 1 ? 'template' : 'templates'} of their own. Nobody else can read {count === 1 ? 'it' : 'them'}.
      </p>
      <div>
        <Button variant="danger" onPress={() => setAsking(true)} isPending={busy}>
          Delete their templates
        </Button>
      </div>
      {problem !== undefined && <ProblemMessage error={problem} action="Could not delete their templates" />}
      <ConfirmDialog
        isOpen={asking}
        title="Delete their narrative templates?"
        confirmLabel="Delete"
        onCancel={() => setAsking(false)}
        onConfirm={() => void remove()}
      >
        {`${count === 1 ? 'The template' : `All ${count} templates`} ${user.fullName} kept for themselves ${count === 1 ? 'is' : 'are'} deleted for good, without being shown to you. If they may come back to writing reports, leave ${count === 1 ? 'it' : 'them'}.`}
      </ConfirmDialog>
    </div>
  );
}
