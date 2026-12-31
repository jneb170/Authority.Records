// What the roles screens share about a role, whoever reads it: how it stands to its default, as text on a tinted pill (the words
// carry it), and the way back to the list.
import { Link } from '@tanstack/react-router';
import type { AgencyRole } from './api';
import { isCustom } from './roleEditor';
import styles from './roles.module.css';

/** A role as its editor reads it, or as the access review does, which is not told what is new in the default. */
type Standing = Pick<AgencyRole, 'kind' | 'isCustomized' | 'isRetired'> & Partial<Pick<AgencyRole, 'pending'>>;

export function RoleBadges({ role }: { role: Standing }) {
  const pending = role.pending?.length ?? 0;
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

export const RolesBreadcrumb = ({ children }: { children: string }) => (
  <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
    <ol>
      <li>
        <Link to="/admin/roles">Roles</Link>
      </li>
      <li aria-current="page">{children}</li>
    </ol>
  </nav>
);
