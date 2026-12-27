// The public demo's banner on every page: that it is the demo, which role the visitor has in it, and the way to another
// (auth/demoRole.ts). A server that offers no choice of role has the words alone.
import { useId, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Repeat2 } from 'lucide-react';
import { useHoldsShownOnce, useTabEditing } from '../auth/activeAgency';
import { changeDemoRole, type DemoRole } from '../auth/demoRole';
import { startPath } from '../auth/returnPath';
import { signInOptionsQuery, type CurrentUser } from '../auth/session';
import { Button } from '../components/Button';
import { ChoiceField } from '../components/ChoiceField';
import { FormDialog } from '../components/FormDialog';
import { ProblemMessage } from '../components/ProblemMessage';
import { StatusMessage } from '../components/StatusMessage';
import { currentEntryOf, visibleNavigation } from './navigation';
import styles from './DemoBanner.module.css';

interface Place {
  pathname: string;
  search: Readonly<Record<string, unknown>>;
}

/**
 * Where a visitor goes on after changing role: this page, so the same record can be compared as two roles see it, when the other
 * role's menu has the entry it is under. Otherwise that role's starting screen, as from Home, which is each role's own.
 */
export function pageAfterRoleChange(
  from: CurrentUser,
  to: CurrentUser,
  { pathname, search }: Place,
  href: string,
): string {
  const entryOf = (user: CurrentUser) =>
    currentEntryOf(
      visibleNavigation(user.permissions, true).flatMap((section) => section.entries),
      pathname,
      search,
    );
  const here = entryOf(from);
  return here !== undefined && here !== '/' && here === entryOf(to) ? href : startPath;
}

export function DemoBanner({ user, ...place }: { user: CurrentUser } & Place) {
  const { data: options } = useQuery(signInOptionsQuery);
  const [open, setOpen] = useState(false);
  const reasonId = useId();
  const editing = useTabEditing();
  const holds = useHoldsShownOnce();
  const roles = options?.demoRoles ?? [];
  const current = roles.find((r) => r.key === user.demoRole);
  // The dialog itself is not work in progress; what the page under it holds is.
  const reason =
    editing === 'lock'
      ? 'Save or release this record first.'
      : editing === 'unsaved' || holds
        ? 'Finish what you are working on first.'
        : undefined;

  return (
    <div className={styles.demo}>
      <p className={styles.text} role="status">
        {current ? (
          <>
            Demo: you are a <strong>{current.name.toLowerCase()}</strong> at a fictional agency.
          </>
        ) : (
          'You are using the public demo as a visitor at a fictional agency.'
        )}{' '}
        All people and records are made up.
        <span className={styles.tip}> Open a record in a second browser to see record locking.</span>
      </p>
      {current && (
        <div className={styles.change}>
          <Button
            // A description is linked to the button only if it is there when the button mounts (AgencySwitcher.tsx).
            key={reason ?? 'enabled'}
            isDisabled={reason !== undefined}
            {...(reason ? { 'aria-describedby': reasonId } : {})}
            onPress={() => setOpen(true)}
          >
            <Repeat2 aria-hidden="true" />
            Switch role
          </Button>
          {reason && (
            <span id={reasonId} className={styles.reason}>
              {reason}
            </span>
          )}
          {open && (
            <SwitchRole user={user} place={place} roles={roles} current={current} onClose={() => setOpen(false)} />
          )}
        </div>
      )}
    </div>
  );
}

function SwitchRole({
  user,
  place,
  roles,
  current,
  onClose,
}: {
  user: CurrentUser;
  place: Place;
  roles: readonly DemoRole[];
  current: DemoRole;
  onClose: () => void;
}) {
  const queryClient = useQueryClient();
  const aboutId = useId();
  const [role, setRole] = useState(current.key);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();

  const change = async () => {
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    const here = window.location.pathname + window.location.search;
    try {
      // On success the page loads afresh as the other role, so nothing here is left to update.
      await changeDemoRole(queryClient, role, (next) => pageAfterRoleChange(user, next, place, here));
    } catch (error) {
      setProblem(error);
      setBusy(false);
    }
  };

  return (
    <FormDialog isOpen title="Switch role" onCancel={() => !busy && onClose()} describedBy={aboutId} holdsInput={false}>
      <p id={aboutId} className={styles.waits}>
        See the same agency with another role’s menu and actions. What you started as a {current.name.toLowerCase()} is
        there when you switch back. Your other tabs start again, without anything not saved in them.
      </p>
      <ChoiceField
        label="Role"
        options={roles.map((r) => ({
          id: r.key,
          label: r.key === current.key ? `${r.name} (now)` : r.name,
          description: r.description,
        }))}
        value={role}
        onChange={setRole}
      />
      {problem !== undefined && (
        <div className={styles.problem}>
          {problem instanceof Error && problem.name === 'EditingInProgress' ? (
            <StatusMessage kind="error" title="Could not switch role">
              {problem.message}
            </StatusMessage>
          ) : (
            <ProblemMessage error={problem} action="Could not switch role" />
          )}
        </div>
      )}
      <div className={styles.actions}>
        <Button onPress={onClose} isDisabled={busy}>
          Cancel
        </Button>
        <Button variant="primary" onPress={() => void change()} isDisabled={busy || role === current.key}>
          {busy ? 'Switching…' : 'Switch role'}
        </Button>
      </div>
    </FormDialog>
  );
}
