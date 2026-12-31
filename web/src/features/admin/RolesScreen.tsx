// The agency's roles (roadmap 1.3R PR 6): the default ones, those it made and those it retired, each marked with how it stands
// to its default. For holders of admin.roles (R23), and read-only for whoever reviews access (audit.read; PR 7), from a read of
// their own; the route answers "Page not found" to anyone else.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { allRolesQuery, reviewRolesQuery, type AgencyRole, type ReviewRole } from './api';
import { RoleBadges } from './RoleBadges';
import { isCustom } from './roleEditor';
import styles from './roles.module.css';

/** What the list shows of a role; the access review is not told what its editors are: what is new in the default, or a notice. */
type ListedRole = Pick<AgencyRole, 'name' | 'displayName' | 'description' | 'kind' | 'isCustomized' | 'isRetired'> &
  Partial<Pick<AgencyRole, 'pending' | 'notice'>>;
const asListed = ({ role, ...rest }: ReviewRole): ListedRole => ({ name: role, ...rest });

export function RolesScreen() {
  const user = useCurrentUser();
  const canManage = hasPermission(user, Permissions.adminRoles);
  const canReview = !canManage && hasPermission(user, Permissions.auditRead);
  const editors = useQuery({ ...allRolesQuery, enabled: canManage });
  const review = useQuery({ ...reviewRolesQuery, enabled: canReview });
  const error = editors.error ?? review.error;
  const roles: ListedRole[] | undefined = canManage ? editors.data?.roles : review.data?.map(asListed);

  useEffect(() => {
    document.title = 'Roles — Authority Records';
  }, []);

  const active = roles?.filter((r) => !r.isRetired) ?? [];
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
        {canManage ? (
          <p>
            A change applies at once to everyone who holds the role. Give a standard role for good on Users, and any role for
            some days, or one of your agency’s own, on the person’s page in Personnel. Starting screens are on{' '}
            <Link to="/admin/roles/settings">Settings by role</Link>.
          </p>
        ) : (
          <p>Open a role to see what it holds and who holds it.</p>
        )}
      </div>
      {!canManage && !canReview ? (
        <p className={styles.note}>Your role cannot open the agency&rsquo;s roles.</p>
      ) : roles ? (
        <div className={styles.sections}>
          <RoleList title="Standard roles" roles={active.filter((r) => !isCustom(r))} />
          <RoleList
            title="Your agency’s own roles"
            roles={active.filter(isCustom)}
            none="None yet. A new role usually starts as a copy of a standard one."
          />
          <RoleList
            title="Retired roles"
            roles={roles.filter((r) => r.isRetired)}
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

function RoleList({ title, roles, none }: { title: string; roles: ListedRole[]; none?: string }) {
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
