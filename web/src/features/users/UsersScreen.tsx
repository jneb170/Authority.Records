// The Users screen (classic B1b, in place of the classic Users page): the users the administrator manages, a page at a time,
// with their roles, primary agency, whether they are active, their sign-in (Unlock when locked out, Reset password) and
// their two-step sign-in (Reset when an authenticator app is set up); New user and Edit open the user's dialog, Delete asks
// first. For holders of admin.users; the route answers "Page not found" to anyone else. Every rule is the server's (classic
// B1a): a refusal is shown as it comes. An administrator's own password and authenticator app are not reset here (the
// server refuses both); their own row links to the account pages that change them.
//
// A temporary password (a new user's, or a reset's) is shown once, in this screen's state only, with Copy, until Done;
// leaving the screen forgets it too. It is in no query cache, URL, storage or log.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import {
  deleteUser,
  resetPassword,
  resetTwoStep,
  unlockUser,
  userKeys,
  userOptionsQuery,
  usersQuery,
  type ManagedUser,
  type UserOptions,
} from './api';
import { UserDialog, type UserDialogMode, type UserSaved } from './UserDialog';
import { isNoAgency } from './userForm';
import type { UsersListParams } from './usersSearch';
import styles from './users.module.css';

/** TemporaryPasswords.Lifetime (roadmap 1.5, D14): the user sets their own password within this many days. */
export const temporaryPasswordDays = 7;

type Asking =
  | { kind: 'delete'; user: ManagedUser }
  | { kind: 'password'; user: ManagedUser }
  | { kind: 'two-step'; user: ManagedUser };

interface Shown {
  password: string;
  forName: string;
}

export function UsersScreen({ params }: { params: UsersListParams }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate({ from: '/admin/users' });
  const canManage = hasPermission(user, Permissions.adminUsers);
  const list = useQuery({ ...usersQuery(params.page, params.size), enabled: canManage });
  const options = useQuery({ ...userOptionsQuery, enabled: canManage });
  const [dialog, setDialog] = useState<UserDialogMode>();
  const [asking, setAsking] = useState<Asking>();
  const [notice, setNotice] = useState<string>();
  const [failure, setFailure] = useState<{ error: unknown; action: string }>();
  const [busy, setBusy] = useState(false);
  const [shown, setShown] = useState<Shown>();

  useEffect(() => {
    document.title = 'Users — Authority Records';
  }, []);

  const openCreate = () => {
    if (!options.data) return;
    setDialog({ kind: 'create' });
  };
  const bindings = useShortcuts({ new: canManage && !dialog && options.data ? openCreate : undefined });

  const refresh = () => queryClient.invalidateQueries({ queryKey: userKeys.all });
  const isSelf = (u: ManagedUser) => u.id.toLowerCase() === user.userId.toLowerCase();

  const showPassword = (password: string, forName: string) => {
    setShown({ password, forName });
    focusAfterDialog(() => document.getElementById('users-temporary-password-title'));
  };

  const saved = async (s: UserSaved) => {
    setDialog(undefined);
    setFailure(undefined);
    if (s.kind === 'created') {
      showPassword(s.temporaryPassword, s.name);
      setNotice('User created successfully.');
    } else setNotice('User updated successfully.');
    await refresh();
  };

  /** Runs a row's action: its notice when done, the server's refusal as it comes when not, and the list read again. */
  const run = async (action: string, send: () => Promise<string>) => {
    if (busy) return;
    setBusy(true);
    setNotice(undefined);
    setFailure(undefined);
    try {
      setNotice(await send());
    } catch (error) {
      setFailure({ error, action });
    } finally {
      setBusy(false);
      await refresh();
    }
  };

  const confirm = () => {
    // Closed before sending, so a second press cannot send it again.
    const target = asking;
    setAsking(undefined);
    if (!target) return;
    const { user: u } = target;
    if (target.kind === 'delete')
      void run('Could not delete the user', async () => {
        await deleteUser(u.id);
        return 'User deleted.';
      });
    else if (target.kind === 'password')
      void run('Could not reset the password', async () => {
        const { temporaryPassword } = await resetPassword(u.id);
        showPassword(temporaryPassword, u.fullName);
        return `Password reset for ${u.fullName}.`;
      });
    else
      void run('Could not reset two-step sign-in', async () => {
        await resetTwoStep(u.id);
        return `Two-step sign-in reset for ${u.fullName}. They will set up a new authenticator app at their next sign-in.`;
      });
  };

  const unlock = (u: ManagedUser) =>
    void run('Could not unlock the user', async () => {
      await unlockUser(u.id);
      return `${u.fullName} is unlocked and can sign in again.`;
    });

  const page = list.data;
  const update = (change: Partial<UsersListParams>) =>
    void navigate({ search: (prev: Partial<UsersListParams>) => ({ ...prev, ...change }) });

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Users"
        meta={page && (page.totalCount === 1 ? '1 user' : `${page.totalCount.toLocaleString('en-US')} users`)}
        actions={
          canManage && (
            <Button variant="primary" onPress={openCreate} isDisabled={!options.data}>
              <Plus aria-hidden="true" />
              New user
              {bindings?.new && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
            </Button>
          )
        }
      />
      <p className={styles.note}>
        The users who share one of your agencies. A change of roles, agencies or Active signs the user out everywhere.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {failure && (
        <ProblemMessage error={failure.error} action={failure.action} onDismiss={() => setFailure(undefined)} />
      )}
      {shown && (
        <TemporaryPassword
          shown={shown}
          onDone={() => {
            setShown(undefined);
            focusAfterDialog(() => document.querySelector<HTMLElement>('h1'));
          }}
        />
      )}
      {!canManage ? (
        <p className={styles.note}>Your role cannot manage users.</p>
      ) : list.error ? (
        <ProblemMessage error={list.error} action="Could not load the users" />
      ) : options.error ? (
        <ProblemMessage error={options.error} action="Could not load the roles and agencies" />
      ) : !page || !options.data ? (
        <p role="status">Loading the users…</p>
      ) : page.items.length === 0 ? (
        <p className={styles.note}>No users found in this jurisdiction.</p>
      ) : (
        <>
          <UserTable
            users={page.items}
            options={options.data}
            busy={busy}
            isSelf={isSelf}
            onEdit={(u) => setDialog({ kind: 'edit', user: u })}
            onAsk={setAsking}
            onUnlock={unlock}
          />
          <Pager
            label="User pages"
            page={page.pageNumber}
            pageSize={params.size}
            totalCount={page.totalCount}
            onPageChange={(p) => update({ page: p })}
            onPageSizeChange={(size) => update({ size, page: 1 })}
          />
        </>
      )}
      {dialog && options.data && (
        <UserDialog
          key={dialog.kind === 'edit' ? dialog.user.id : 'new'}
          mode={dialog}
          options={options.data}
          onCancel={() => setDialog(undefined)}
          onSaved={saved}
        />
      )}
      <ConfirmDialog
        isOpen={asking?.kind === 'delete'}
        title="Delete User"
        confirmLabel="Delete"
        onCancel={() => setAsking(undefined)}
        onConfirm={confirm}
      >
        {asking && `Permanently delete user "${asking.user.fullName}"? This cannot be undone.`}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={asking?.kind === 'password'}
        title="Reset password"
        confirmLabel="Reset password"
        onCancel={() => setAsking(undefined)}
        onConfirm={confirm}
      >
        {asking &&
          `Replace the password of "${asking.user.fullName}" with a temporary one? Their current password stops working, they are signed out everywhere, and they choose their own password when they sign in with the temporary one, within ${temporaryPasswordDays} days. Confirm who is asking before you do this.`}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={asking?.kind === 'two-step'}
        title="Reset two-step sign-in"
        confirmLabel="Reset two-step sign-in"
        onCancel={() => setAsking(undefined)}
        onConfirm={confirm}
      >
        {asking &&
          `Turn off the authenticator app for "${asking.user.fullName}"? Their old app and recovery codes stop working, they are signed out everywhere, and at their next sign-in they choose a new password and set up a new app. Confirm who is asking before you do this.`}
      </ConfirmDialog>
    </>
  );
}

function UserTable({
  users,
  options,
  busy,
  isSelf,
  onEdit,
  onAsk,
  onUnlock,
}: {
  users: ManagedUser[];
  options: UserOptions;
  busy: boolean;
  isSelf: (u: ManagedUser) => boolean;
  onEdit: (u: ManagedUser) => void;
  onAsk: (asking: Asking) => void;
  onUnlock: (u: ManagedUser) => void;
}) {
  const roleName = (name: string) => options.roles.find((r) => r.name === name)?.displayName ?? name;
  const agencyName = (id: string) => (isNoAgency(id) ? '—' : (options.agencies.find((a) => a.id === id)?.name ?? '—'));
  return (
    <div className={styles.tableShell}>
      <table className={styles.table}>
        <caption className="sr-only">Users</caption>
        <thead>
          <tr>
            <th scope="col">Name</th>
            <th scope="col">Email</th>
            <th scope="col">Roles</th>
            <th scope="col">Primary agency</th>
            <th scope="col">Active</th>
            <th scope="col">Sign-in</th>
            <th scope="col">Two-step</th>
            <th scope="col">
              <span className="sr-only">Delete</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {users.map((u) => {
            const self = isSelf(u);
            return (
              <tr key={u.id} className={u.isActive ? undefined : styles.inactiveRow}>
                <th scope="row" className={styles.nameCell}>
                  <Button variant="quiet" className={styles.nameButton} onPress={() => onEdit(u)} isDisabled={busy}>
                    <span className="sr-only">Edit</span> {u.fullName}
                  </Button>
                  {self && <span className={styles.you}>(you)</span>}
                </th>
                <td data-label="Email" className={styles.email}>
                  {u.email}
                </td>
                <td data-label="Roles">{u.roles.map(roleName).join(', ') || '—'}</td>
                <td data-label="Primary agency">{agencyName(u.primaryAgencyId)}</td>
                <td data-label="Active">{u.isActive ? 'Yes' : 'No'}</td>
                <td data-label="Sign-in">
                  <div className={styles.cellActions}>
                    {u.isLockedOut ? (
                      <>
                        <span className={`${styles.badge} ${styles.badgeDanger}`}>Locked</span>
                        <Button onPress={() => onUnlock(u)} isDisabled={busy}>
                          Unlock <span className="sr-only">{u.fullName}</span>
                        </Button>
                      </>
                    ) : (
                      <span className={styles.muted}>OK</span>
                    )}
                    {self ? (
                      <a href="/account/set-password" className={styles.accountLink}>
                        Change your password
                      </a>
                    ) : (
                      <Button onPress={() => onAsk({ kind: 'password', user: u })} isDisabled={busy}>
                        Reset password <span className="sr-only">of {u.fullName}</span>
                      </Button>
                    )}
                  </div>
                </td>
                <td data-label="Two-step">
                  <div className={styles.cellActions}>
                    {u.mfaEnabled ? (
                      <>
                        <span className={`${styles.badge} ${styles.badgeOn}`}>On</span>
                        {self ? (
                          <a href="/account/mfa" className={styles.accountLink}>
                            Manage your two-step sign-in
                          </a>
                        ) : (
                          <Button onPress={() => onAsk({ kind: 'two-step', user: u })} isDisabled={busy}>
                            Reset <span className="sr-only">two-step sign-in of {u.fullName}</span>
                          </Button>
                        )}
                      </>
                    ) : (
                      <span className={`${styles.badge} ${styles.badgeWarning}`}>Not set up</span>
                    )}
                  </div>
                </td>
                <td data-label="Delete">
                  <Button variant="danger" onPress={() => onAsk({ kind: 'delete', user: u })} isDisabled={busy}>
                    Delete <span className="sr-only">{u.fullName}</span>
                  </Button>
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

/** The temporary password, shown this once (D14; CJIS IA-5 e): Copy, then Done forgets it. */
function TemporaryPassword({ shown, onDone }: { shown: Shown; onDone: () => void }) {
  const [copied, setCopied] = useState<string>();
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(shown.password);
      setCopied('Copied.');
    } catch {
      setCopied('This browser did not allow copying. Select the password and copy it.');
    }
  };
  return (
    <section className={styles.password} aria-labelledby="users-temporary-password-title">
      <h2 id="users-temporary-password-title" tabIndex={-1} className={styles.passwordTitle}>
        Temporary password for {shown.forName}
      </h2>
      <p>Give this password to the user in person. It is shown only now.</p>
      <div className={styles.passwordRow}>
        <code className={styles.passwordValue} aria-label="Temporary password">
          {shown.password}
        </code>
        <Button onPress={() => void copy()}>Copy</Button>
        <span role="status" className={styles.muted}>
          {copied}
        </span>
      </div>
      <p>
        <strong>The user must change it at first sign-in, within {temporaryPasswordDays} days.</strong>
      </p>
      <Button variant="primary" onPress={onDone}>
        Done
      </Button>
    </section>
  );
}
