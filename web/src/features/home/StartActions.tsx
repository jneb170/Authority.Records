// Quick ways to start a record (Documents/specs/web-home.md, "Start"): one compact row, a button for each kind the person
// may write, to its new-record form, and Search. It leads the page of somebody who writes their own reports, stands under
// the queues of a reviewer who also writes, and is left off a page whose job starts none (layout.ts; the "New" button of
// each list and the menu still start one). It is small wherever it stands: what is waiting is what home is for. A kind the
// person cannot read or write, its module switched off or the permission missing, has no button.
import { Link } from '@tanstack/react-router';
import { FileText, Gavel, MessageSquareText, Search, Ticket } from 'lucide-react';
import type { ReactNode } from 'react';
import { Permissions } from '../../auth/permissions';
import styles from './home.module.css';

interface Action {
  key: string;
  needs: string[];
  link: (props: { className: string; 'aria-label': string }, children: ReactNode) => ReactNode;
  icon: ReactNode;
  /** What the button says; "New" stands before the row, and in each button's own name. */
  what: string;
}

const actions: Action[] = [
  {
    key: 'incident',
    needs: [Permissions.incidentRead, Permissions.incidentWrite],
    link: (props, children) => (
      <Link {...props} to="/incidents/start" search={{}}>
        {children}
      </Link>
    ),
    icon: <FileText aria-hidden="true" />,
    what: 'Incident report',
  },
  {
    key: 'arrest',
    needs: [Permissions.arrestRead, Permissions.arrestWrite],
    link: (props, children) => (
      <Link {...props} to="/arrests/new" search={{}}>
        {children}
      </Link>
    ),
    icon: <Gavel aria-hidden="true" />,
    what: 'Arrest',
  },
  {
    key: 'citation',
    needs: [Permissions.citationRead, Permissions.citationWrite],
    link: (props, children) => (
      <Link {...props} to="/citations/new" search={{}}>
        {children}
      </Link>
    ),
    icon: <Ticket aria-hidden="true" />,
    what: 'Citation',
  },
  {
    key: 'field-contact',
    // Its place is one of the location index, so recording one needs location.read too (field-contacts/routes.tsx).
    needs: [Permissions.fieldContactRead, Permissions.fieldContactWrite, Permissions.locationRead],
    link: (props, children) => (
      <Link {...props} to="/field-contacts/new">
        {children}
      </Link>
    ),
    icon: <MessageSquareText aria-hidden="true" />,
    what: 'Field contact',
  },
];

export function StartActions({ can }: { can: (permission: string) => boolean }) {
  const shown = actions.filter((a) => a.needs.every(can));
  // The search screen is for anyone who reads records; it is offered beside the new-record forms, not alone.
  const search = can(Permissions.recordsRead);
  if (shown.length === 0) return null;
  return (
    <section className={styles.section} aria-labelledby="home-start-title">
      <h2 id="home-start-title" className="sr-only">
        Start
      </h2>
      <div className={styles.start}>
        <span className={styles.startLead} aria-hidden="true">
          New
        </span>
        <ul className={styles.startRow}>
          {shown.map((a) => (
            <li key={a.key}>
              {a.link(
                { className: styles.startAction ?? '', 'aria-label': `New ${a.what.toLowerCase()}` },
                <>
                  {a.icon}
                  {a.what}
                </>,
              )}
            </li>
          ))}
          {search && (
            <li className={styles.startSearch}>
              <Link className={styles.startAction} to="/search" aria-label="Search records">
                <Search aria-hidden="true" />
                Search
              </Link>
            </li>
          )}
        </ul>
      </div>
    </section>
  );
}
