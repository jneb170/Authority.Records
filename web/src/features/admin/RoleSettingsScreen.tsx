// Settings by role (roadmap 3.11 PR 11, D20 to D22, D30): what the agency gives the people of each role of the settings that say
// how the product starts for them, what it gives everyone, and the order of the roles, which decides whose settings somebody with
// several gets. For a holder of admin.roles; the value for everyone is the agency's own setting and needs admin.config. None of it
// gives or takes a permission. The server is the authority on every value and lock.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { AlertTriangle, Lock, Pencil, Trash2 } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  refreshRoleSettings,
  resetValueByRole,
  roleSettingsQuery,
  type RoleRank,
  type RoleSetting,
  type SettingByRole,
} from './api';
import { RoleOrderSection } from './RoleOrderSection';
import { choiceLabel, ValueByRoleDialog, type ValueFor } from './ValueByRoleDialog';
import styles from './roleSettings.module.css';

export function RoleSettingsScreen() {
  const { data, error } = useQuery(roleSettingsQuery);

  useEffect(() => {
    document.title = 'Settings by role — Authority Records';
  }, []);

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Settings by role"
        meta="How the product starts for the people of each role"
      />
      <p className={styles.note}>
        Nothing here changes what anybody may see or do: that is on <Link to="/admin/roles">Roles</Link>.
      </p>
      {data ? (
        <div className={styles.sections}>
          {data.settings.map((s) => (
            <SettingSection key={s.key} setting={s} roles={data.order} />
          ))}
          <RoleOrderSection order={data.order} isOwn={data.orderIsOwn} />
        </div>
      ) : error ? (
        <ProblemMessage error={error} action="Could not load the settings by role" />
      ) : (
        <p role="status">Loading the settings by role…</p>
      )}
    </>
  );
}

/** More roles than this with nothing of their own are one line of a setting's list, until they are asked for. */
const foldFrom = 5;

function SettingSection({ setting, roles }: { setting: SettingByRole; roles: RoleRank[] }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const [open, setOpen] = useState<ValueFor>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [clearing, setClearing] = useState<string>();
  const heading = useRef<HTMLHeadingElement>(null);
  const names = new Map(roles.map((r) => [r.role, r]));
  const headingId = `setting-${setting.key}`;
  // A role with nothing of its own, and nothing to be warned of, says only "The same as everyone". Many of them are
  // one line until they are asked for: the page shows what was set, and has a setting for each thing a role can be given.
  const [all, setAll] = useState(false);
  const plain = (given: RoleSetting) =>
    given.ownValue === null && given.value === setting.agencyValue && !names.get(given.role)?.isRetired;
  const same = setting.roles.filter(plain);
  const folds = same.length > foldFrom;
  const listed = folds && !all ? setting.roles.filter((given) => !plain(given)) : setting.roles;

  const change = (target: ValueFor) => {
    setNotice(undefined);
    setProblem(undefined);
    setOpen(target);
  };
  const clear = async (role: string, name: string) => {
    setNotice(undefined);
    setProblem(undefined);
    setClearing(role);
    try {
      await resetValueByRole(role, setting.key);
      await refreshRoleSettings(queryClient);
      setNotice(`${setting.title}: ${name} has no value of its own now.`);
      // The button went with the value.
      focusAfterDialog(() => heading.current);
    } catch (e) {
      setProblem(e);
    } finally {
      setClearing(undefined);
    }
  };

  return (
    <section aria-labelledby={headingId} className={styles.section}>
      <h2 id={headingId} ref={heading} tabIndex={-1}>
        {setting.title}
      </h2>
      <p className={styles.note}>{setting.description}</p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not take the value away"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      <ul className={styles.rows} aria-label={`${setting.title} by role`}>
        <li className={styles.row}>
          <div className={styles.who}>
            <h3>Everyone</h3>
            <p>
              {setting.agencyOwnValue === null
                ? `${choiceLabel(setting, setting.agencyValue)}, the standard`
                : choiceLabel(setting, setting.agencyOwnValue)}
            </p>
            {setting.agencyLocked && <LockNote>Locked: nobody who can open it may have another</LockNote>}
          </div>
          {hasPermission(user, Permissions.adminConfig) ? (
            <Button
              onPress={() =>
                change({ role: null, name: 'everyone', value: setting.agencyOwnValue, locked: setting.agencyLocked })
              }
            >
              <Pencil aria-hidden="true" />
              Change <span className="sr-only">for everyone</span>
            </Button>
          ) : (
            <p className={styles.note}>Set by somebody who may change the agency&rsquo;s settings.</p>
          )}
        </li>
        {listed.map((given) => {
          const rank = names.get(given.role);
          const name = rank?.name ?? given.role;
          return (
            <li key={given.role} className={styles.row}>
              <div className={styles.who}>
                <h3>{name}</h3>
                <RoleValue setting={setting} given={given} isRetired={rank?.isRetired ?? false} />
              </div>
              {rank?.isRetired ? null : given.lockedAbove === null ? (
                <Button onPress={() => change({ role: given.role, name, value: given.ownValue, locked: given.locked })}>
                  <Pencil aria-hidden="true" />
                  Change <span className="sr-only">for {name}</span>
                </Button>
              ) : given.ownValue !== null ? (
                <Button
                  onPress={() => void clear(given.role, name)}
                  isPending={clearing === given.role}
                  isDisabled={clearing !== undefined && clearing !== given.role}
                >
                  <Trash2 aria-hidden="true" />
                  Take away <span className="sr-only">the value of {name}</span>
                </Button>
              ) : null}
            </li>
          );
        })}
        {folds && (
          <li className={styles.row}>
            <p className={styles.note}>
              {all
                ? 'Every role is listed.'
                : `${same.length} ${listed.length > 0 ? 'other roles' : 'roles'} have the same as everyone.`}
            </p>
            <Button variant="quiet" aria-expanded={all} onPress={() => setAll(!all)}>
              {all ? 'Show only what was set' : 'Show all roles'}
              <span className="sr-only">: {setting.title}</span>
            </Button>
          </li>
        )}
      </ul>
      {open && (
        <ValueByRoleDialog
          setting={setting}
          target={open}
          onClose={() => setOpen(undefined)}
          onSaved={(message) => {
            setOpen(undefined);
            setNotice(message);
          }}
        />
      )}
    </section>
  );
}

function RoleValue({ setting, given, isRetired }: { setting: SettingByRole; given: RoleSetting; isRetired: boolean }) {
  if (isRetired)
    return (
      <p>
        Retired
        {given.ownValue !== null && `: ${choiceLabel(setting, given.ownValue)} is kept for when it is reinstated`}.
      </p>
    );
  if (given.ownValue === null)
    return (
      <>
        <p>The same as everyone</p>
        {/* The server passes over a value the role's permissions don't open, and its lock with it. */}
        {given.value !== setting.agencyValue && (
          <p className={styles.caution}>
            <AlertTriangle aria-hidden="true" />
            <span>
              This role&rsquo;s permissions don&rsquo;t open {choiceLabel(setting, setting.agencyValue)}, so its people
              don&rsquo;t start there unless another role of theirs opens it.
            </span>
          </p>
        )}
      </>
    );
  return (
    <>
      <p>{choiceLabel(setting, given.ownValue)}</p>
      {given.locked && <LockNote>Locked: its people can&rsquo;t choose their own</LockNote>}
      {given.lockedAbove !== null && (
        <p className={styles.caution}>
          <AlertTriangle aria-hidden="true" />
          Not used while the value for everyone is locked.
        </p>
      )}
      {!given.canOpen && (
        <p className={styles.caution}>
          <AlertTriangle aria-hidden="true" />
          <span>
            This role&rsquo;s permissions don&rsquo;t open it, so its people don&rsquo;t start there unless another role
            of theirs opens it.
          </span>
        </p>
      )}
    </>
  );
}

function LockNote({ children }: { children: React.ReactNode }) {
  return (
    <p className={styles.lock}>
      <Lock aria-hidden="true" />
      {children}
    </p>
  );
}
