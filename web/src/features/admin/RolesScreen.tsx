// The agency's roles (roadmap 1.3R PR 6): the default ones, those it made and those it retired, each marked with how it stands
// to its default. For holders of admin.roles (R23); the route answers "Page not found" to anyone else.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { allRolesQuery, type AgencyRole } from './api';
import { isCustom } from './roleEditor';
import styles from './roles.module.css';

/** How a role stands, as text on a tinted pill: the words carry it. */
export function RoleBadges({ role }: { role: AgencyRole }) {
  const pending = role.pending.length;
  // A custom role never follows a default, so it is never "changed" from one.
  const changed = !isCustom(role) && role.isCustomized;
  if (!isCustom(role) && !changed && !role.isRetired && pending === 0) return null;
  return (
    <span className={styles.badges}>
      {isCustom(role) && <span className={`${styles.badge} ${styles.badgeNeutral}`}>Custom</span>}
      {changed && <span className={styles.badge}>Changed</span>}
      {role.isRetired && <span className={`${styles.badge} ${styles.badgeNeutral}`}>Retired</span>}
      {pending > 0 && (
        <span className={`${styles.badge} ${styles.badgeWarning}`}>
          {pending === 1 ? '1 new in the default' : `${pending} new in the default`}
        </span>
      )}
    </span>
  );
}

export function RolesScreen() {
  const user = useCurrentUser();
  const canManage = hasPermission(user, Permissions.adminRoles);
  const { data, error } = useQuery({ ...allRolesQuery, enabled: canManage });

  useEffect(() => {
    document.title = 'Roles — Authority Records';
  }, []);

  const active = data?.roles.filter((r) => !r.isRetired) ?? [];
  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Roles"
        meta="What each role lets its people see and do"
        actions={
          canManage && (
            <Link className={styles.primaryLink} to="/admin/roles/new">
              <Plus aria-hidden="true" />
              New role
            </Link>
          )
        }
      />
      <div className={styles.note}>
        <p>
          A change to a role applies at once to everyone who holds it, and is written to the audit log. Give the
          standard roles to people on Users; the screen for giving people a role of your agency’s own comes with a later update. Where the people of a role start after signing in is on{' '}
          <Link to="/admin/roles/settings">Settings by role</Link>.
        </p>
      </div>
      {!canManage ? (
        <p className={styles.note}>Your role cannot manage the agency&rsquo;s roles.</p>
      ) : data ? (
        <div className={styles.sections}>
          <RoleList title="Standard roles" roles={active.filter((r) => !isCustom(r))} />
          <RoleList
            title="Your agency’s own roles"
            roles={active.filter(isCustom)}
            none="None yet. A new role usually starts as a copy of a standard one."
          />
          <RoleList
            title="Retired roles"
            roles={data.roles.filter((r) => r.isRetired)}
            none="None. A role nobody needs can be retired: it then grants nothing, and is kept for the history."
          />
        </div>
      ) : error ? (
        <ProblemMessage error={error} action="Could not load the roles" />
      ) : (
        <p role="status">Loading the roles…</p>
      )}
    </>
  );
}

function RoleList({ title, roles, none }: { title: string; roles: AgencyRole[]; none?: string }) {
  return (
    <section aria-label={title} className={styles.section}>
      <h2>{title}</h2>
      {roles.length === 0 ? (
        <p className={styles.note}>{none ?? 'None.'}</p>
      ) : (
        <ul className={styles.rows} aria-label={title}>
          {roles.map((role) => (
            <li key={role.name} className={styles.row}>
              <div className={styles.who}>
                <h3>
                  <Link className="standaloneLink" to="/admin/roles/$role" params={{ role: role.name }}>
                    {role.displayName}
                  </Link>
                </h3>
                {role.description && <p>{role.description}</p>}
                {role.notice && <p className={styles.warning}>{role.notice}</p>}
              </div>
              <RoleBadges role={role} />
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
