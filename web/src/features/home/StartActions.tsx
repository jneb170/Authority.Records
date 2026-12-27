// Quick ways to start a record (Documents/specs/web-home.md, "Start"): a button for each kind the person may write, to
// its new-record form. For someone who writes their own reports it leads the page, large enough for a thumb on a phone;
// for someone at a desk it is a row of ordinary buttons under their queues. A kind the person cannot read or write, its
// module switched off or the permission missing, has no button.
import { Link } from '@tanstack/react-router';
import { FileText, Gavel, MessageSquareText, Search, Ticket } from 'lucide-react';
import type { ReactNode } from 'react';
import { Permissions } from '../../auth/permissions';
import type { Lead } from './workCards';
import styles from './home.module.css';

interface Action {
  key: string;
  needs: string[];
  link: (className: string, children: ReactNode) => ReactNode;
  icon: ReactNode;
  /** "incident report", after "New". */
  what: string;
}

const actions: Action[] = [
  {
    key: 'incident',
    needs: [Permissions.incidentRead, Permissions.incidentWrite],
    link: (className, children) => (
      <Link className={className} to="/incidents/new" search={{}}>
        {children}
      </Link>
    ),
    icon: <FileText aria-hidden="true" />,
    what: 'incident report',
  },
  {
    key: 'arrest',
    needs: [Permissions.arrestRead, Permissions.arrestWrite],
    link: (className, children) => (
      <Link className={className} to="/arrests/new" search={{}}>
        {children}
      </Link>
    ),
    icon: <Gavel aria-hidden="true" />,
    what: 'arrest',
  },
  {
    key: 'citation',
    needs: [Permissions.citationRead, Permissions.citationWrite],
    link: (className, children) => (
      <Link className={className} to="/citations/new" search={{}}>
        {children}
      </Link>
    ),
    icon: <Ticket aria-hidden="true" />,
    what: 'citation',
  },
  {
    key: 'field-contact',
    // Its place is one of the location index, so recording one needs location.read too (field-contacts/routes.tsx).
    needs: [Permissions.fieldContactRead, Permissions.fieldContactWrite, Permissions.locationRead],
    link: (className, children) => (
      <Link className={className} to="/field-contacts/new">
        {children}
      </Link>
    ),
    icon: <MessageSquareText aria-hidden="true" />,
    what: 'field contact',
  },
];

export function StartActions({ can, lead }: { can: (permission: string) => boolean; lead: Lead }) {
  const shown = actions.filter((a) => a.needs.every(can));
  // The search screen is for anyone who reads records; it is offered beside the new-record forms, not alone.
  const search = can(Permissions.recordsRead);
  if (shown.length === 0) return null;
  const big = lead === 'field';
  return (
    <section className={styles.section} aria-labelledby="home-start-title">
      <h2 id="home-start-title" className={big ? styles.sectionTitleSpaced : 'sr-only'}>
        Start
      </h2>
      <ul className={big ? styles.startBig : styles.startRow}>
        {shown.map((a) => (
          <li key={a.key}>
            {a.link(
              (big ? styles.startAction : styles.startActionSmall) ?? '',
              <>
                <span className={styles.startIcon}>{a.icon}</span>
                <span>New {a.what}</span>
              </>,
            )}
          </li>
        ))}
        {search && (
          <li>
            <Link className={big ? styles.startAction : styles.startSearch} to="/search">
              {big ? (
                <span className={styles.startIcon}>
                  <Search aria-hidden="true" />
                </span>
              ) : (
                <Search aria-hidden="true" />
              )}
              Search records
            </Link>
          </li>
        )}
      </ul>
    </section>
  );
}
