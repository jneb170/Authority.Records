// The field contacts' other screens, under every one's heading (roadmap 1.17 PR 8b): the list, the search, what waits for a
// review and the retention queue are one step apart, and one the user may not use is not named.
import { Link } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import styles from './field-contacts.module.css';

const pages = [
  { to: '/field-contacts', label: 'All', needs: Permissions.fieldContactRead },
  { to: '/field-contacts/search', label: 'Find', needs: Permissions.fieldContactRead },
  { to: '/field-contacts/review', label: 'To review', needs: Permissions.fieldContactReview },
  { to: '/field-contacts/retention', label: 'Retention', needs: Permissions.fieldContactManage },
] as const;

export function ContactPages() {
  const user = useCurrentUser();
  const shown = pages.filter((p) => hasPermission(user, p.needs));
  return (
    <nav aria-label="Field contact screens" className={styles.pages}>
      <ul>
        {shown.map((p) => (
          <li key={p.to}>
            {/* The router marks the current one (aria-current); its filters and page do not count. */}
            <Link to={p.to} activeOptions={{ exact: true, includeSearch: false }}>
              {p.label}
            </Link>
          </li>
        ))}
      </ul>
    </nav>
  );
}
