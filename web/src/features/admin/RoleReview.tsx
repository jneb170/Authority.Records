// One role as whoever reviews access reads it (roadmap 1.3R, PR 7, question 11; audit.read without admin.roles): what it holds, by
// module and in words, and who holds it. Nothing here changes anything, and nothing needs the catalogue or the preview, which are for
// whoever edits roles.
import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Button } from '../../components/Button';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { NotFoundScreen } from '../../layout/NotFoundScreen';
import { reviewRolesQuery, type ReviewRole } from './api';
import { scopeName } from './roleEditor';
import { RoleBadges, RolesBreadcrumb } from './RoleBadges';
import { RoleHolders } from './RoleHolders';
import { count } from './roleWords';
import personStyles from './person.module.css';
import styles from './roles.module.css';

export function RoleReview({ roleKey }: { roleKey: string }) {
  const roles = useQuery(reviewRolesQuery);
  const role = roles.data?.find((r) => r.role === roleKey);
  const title = role?.displayName ?? 'Role';

  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  if (roles.data && !role) return <NotFoundScreen />;
  return (
    <>
      <RolesBreadcrumb>{title}</RolesBreadcrumb>
      {/* A key of its own, so the heading of the role that was loaded takes the focus a navigation gives. */}
      <PageHeader
        key={title}
        eyebrow="Administration"
        title={title}
        {...(role?.description ? { meta: role.description } : {})}
      />
      {roles.error ? (
        <ProblemMessage error={roles.error} action="Could not load the role" />
      ) : !role ? (
        <p role="status">Loading the role…</p>
      ) : (
        <div className={styles.sections}>
          <RoleBadges role={role} />
          {role.isRetired && (
            <StatusMessage kind="info" title="This role is retired">
              It gives nothing and is offered nowhere. It keeps what it held, for the history.
            </StatusMessage>
          )}
          <div className={styles.columns}>
            <Grants role={role} />
            <RoleHolders roleKey={role.role} reader="reviewer" />
          </div>
        </div>
      )}
    </>
  );
}

function Grants({ role }: { role: ReviewRole }) {
  const modules = new Map<string, { name: string; grants: ReviewRole['grants'] }>();
  for (const grant of role.grants) {
    const module = modules.get(grant.module);
    if (module) module.grants.push(grant);
    else modules.set(grant.module, { name: grant.moduleName, grants: [grant] });
  }
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const allOpen = [...modules.keys()].every((m) => open.has(m));
  const toggle = (module: string, isOpen: boolean) => {
    if (isOpen === open.has(module)) return;
    const next = new Set(open);
    if (isOpen) next.add(module);
    else next.delete(module);
    setOpen(next);
  };
  return (
    <section aria-labelledby="role-holds" className={styles.panel}>
      <div className={styles.panelHead}>
        <h2 id="role-holds">What it holds</h2>
        {modules.size > 0 && (
          <Button onPress={() => setOpen(allOpen ? new Set() : new Set(modules.keys()))}>
            {allOpen ? 'Close all' : 'Open all'}
          </Button>
        )}
      </div>
      {modules.size === 0 ? (
        <p>Nothing: this role holds no permission.</p>
      ) : (
        <div>
          {[...modules].map(([key, { name, grants }]) => (
            <details
              key={key}
              className={styles.module}
              open={open.has(key)}
              onToggle={(e) => toggle(key, e.currentTarget.open)}
            >
              <summary>
                {name}
                <span className={styles.count}>{count(grants.length, 'permission')}</span>
              </summary>
              {open.has(key) && (
                <ul className={personStyles.permissions} aria-label={name}>
                  {grants.map((g) => (
                    <li key={g.permission}>
                      <span className={personStyles.value}>{g.description}</span>
                      <span className={personStyles.rowLine}>{scopeName(g.scope)}</span>
                    </li>
                  ))}
                </ul>
              )}
            </details>
          ))}
        </div>
      )}
    </section>
  );
}
